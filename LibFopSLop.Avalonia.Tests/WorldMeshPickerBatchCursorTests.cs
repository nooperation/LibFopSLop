using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldMeshPickerBatchCursorTests
    {
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void CursorMatchesTheLinearFirstMatchSearchForOverlappingUnsortedBatches(int seed)
        {
            var random = new Random(seed);
            const int indexCount = 600;
            var batches = new List<WorldDrawBatch>();
            for (var count = 0; count < 12; count++)
            {
                var start = random.Next(0, indexCount);
                var length = random.Next(0, 120);
                batches.Add(new WorldDrawBatch(
                    start,
                    length,
                    new WorldSurfaceMaterial(),
                    Vector3.Zero,
                    false,
                    Array.Empty<Guid>(),
                    Array.Empty<float>(),
                    Array.Empty<float>()));
            }

            var mesh = new WorldMesh(
                new WorldVertex[1],
                new uint[indexCount],
                batches,
                new Dictionary<Guid, WorldTextureAsset>(),
                1);
            var cursor = new WorldMeshPicker.BatchMaterialCursor(batches);
            for (var index = 0; index + 2 < indexCount; index += 3)
            {
                var expected = WorldMeshPicker.FindBatchMaterial(mesh, index);
                var actual = cursor.Find(index);
                Assert.Same(expected, actual);
            }
        }

        [Fact]
        public void CursorFollowsContiguousBatches()
        {
            var first = new WorldSurfaceMaterial();
            var second = new WorldSurfaceMaterial();
            WorldDrawBatch Batch(int start, int count, WorldSurfaceMaterial material) => new(
                start,
                count,
                material,
                Vector3.Zero,
                false,
                Array.Empty<Guid>(),
                Array.Empty<float>(),
                Array.Empty<float>());

            var cursor = new WorldMeshPicker.BatchMaterialCursor([Batch(6, 6, second), Batch(0, 6, first)]);
            Assert.Same(first, cursor.Find(0));
            Assert.Same(first, cursor.Find(3));
            Assert.Same(second, cursor.Find(6));
            Assert.Same(second, cursor.Find(9));
            Assert.Null(cursor.Find(12));
        }
    }
}
