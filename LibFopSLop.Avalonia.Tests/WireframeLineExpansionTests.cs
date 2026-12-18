using LibFopSLop.Avalonia.Controls;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WireframeLineExpansionTests
    {
        [Fact]
        public void EachTriangleBecomesItsThreeEdgesAtTwiceTheIndexOffset()
        {
            int[] triangles = [0, 1, 2, 2, 1, 3];
            var lines = new int[triangles.Length * 2];

            OpenGlApi.ExpandTriangleEdges(triangles, lines);

            Assert.Equal(new[] { 0, 1, 1, 2, 2, 0, 2, 1, 1, 3, 3, 2 }, lines);
        }

        [Fact]
        public void ATriangleRangeMapsToTheDoubledLineRange()
        {
            // A draw of triangles [start, start + count) is the line draw [2 * start, 2 * (start + count)).
            int[] triangles = [4, 5, 6, 7, 8, 9, 10, 11, 12];
            var all = new int[triangles.Length * 2];
            OpenGlApi.ExpandTriangleEdges(triangles, all);
            var tail = new int[6];

            OpenGlApi.ExpandTriangleEdges(triangles.AsSpan(3, 3), tail);

            Assert.Equal(all.AsSpan(6, 6).ToArray(), tail);
        }
    }
}
