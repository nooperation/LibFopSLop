using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ObjectWeightsTests
    {
        private static WorldSceneObject Prim(uint localId, uint parent, Vector3 position, Vector3 scale, WorldPrimitiveShape shape = WorldPrimitiveShape.Box) =>
            new(
                Guid.Parse($"00000000-0000-0000-0000-{localId:D12}"),
                localId,
                parent,
                position,
                Quaternion.Identity,
                scale,
                shape,
                Vector4.One);

        private static WorldSceneSnapshot Scene(params WorldSceneObject[] objects) => new(
            1,
            1,
            objects,
            Array.Empty<WorldTerrainPatch>(),
            new Dictionary<Guid, WorldTextureAsset>(),
            new WorldTerrainMaterial(Array.Empty<Guid>(), [0f, 0f, 0f, 0f], [0f, 0f, 0f, 0f]));

        [Theory]
        [InlineData(100, 5000, 15000u, "; this land has room for 4", true)]
        [InlineData(14990, 20000, 15000u, "; this land has room for 10 more", false)]
        [InlineData(15000, 15000, 0u, "; this land is full", false)]
        [InlineData(15010, 15000, 0u, "; this land is full", false)]
        [InlineData(0, 0, 15000u, "", false)]
        public void SaysHowMuchMoreTheLandTakes(int used, int most, uint regionMost, string expected, bool isStart)
        {
            var text = ObjectWeightsViewModel.DescribeRoom(used, most, regionMost);
            if (isStart)
            {
                Assert.StartsWith(expected, text, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(expected, text);
            }
        }

        [Fact]
        public void LinksetCountsRootsAndChildrenButNotSeatedAvatars()
        {
            var root = Prim(1, 0, new Vector3(10, 10, 10), Vector3.One);
            var child = Prim(2, 1, new Vector3(1, 0, 0), Vector3.One);
            var sitter = Prim(3, 1, new Vector3(0, 0, 1), Vector3.One, WorldPrimitiveShape.Avatar);
            var other = Prim(4, 0, new Vector3(50, 50, 10), Vector3.One);
            var info = WorldObjectWeights.Compute(Scene(root, child, sitter, other), [root.Id], new Vector3(10, 5, 10), MathF.PI / 3f, 1280, 720, 1.125f);

            Assert.Equal(1, info.Roots);
            Assert.Equal(2, info.Parts);
            Assert.False(info.MeshLodsPartial);
            Assert.True(info.DisplayWeight > 0);
        }

        [Fact]
        public void PrimLodTrianglesRiseWithDetail()
        {
            var sphere = Prim(1, 0, new Vector3(10, 10, 10), Vector3.One, WorldPrimitiveShape.Sphere);
            var info = WorldObjectWeights.Compute(Scene(sphere), [sphere.Id], new Vector3(10, 5, 10), MathF.PI / 3f, 1280, 720, 1.125f);

            Assert.True(info.HighTriangles > info.MediumTriangles);
            Assert.True(info.MediumTriangles > info.LowTriangles);
            Assert.True(info.LowTriangles >= info.LowestTriangles);
            Assert.True(info.LowestTriangles > 0);
            Assert.Equal(3, info.Lod);
            Assert.Equal(info.HighTriangles, info.TrianglesShown);
        }

        [Fact]
        public void ChildrenUseTheirOwnWorldPositionForTheShownLevel()
        {
            // The root is near the camera; its child sits 200 m away along the root's rotated X axis.
            var root = Prim(1, 0, new Vector3(10, 10, 10), Vector3.One, WorldPrimitiveShape.Sphere) with
            {
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
            };
            var child = Prim(2, 1, new Vector3(200, 0, 0), Vector3.One, WorldPrimitiveShape.Sphere);
            var camera = new Vector3(10, 7, 10);
            var info = WorldObjectWeights.Compute(Scene(root, child), [root.Id], camera, MathF.PI / 3f, 1280, 720, 1.125f);
            var single = WorldObjectWeights.Compute(Scene(root), [root.Id], camera, MathF.PI / 3f, 1280, 720, 1.125f);

            Assert.Equal(2 * single.HighTriangles, info.HighTriangles);
            Assert.True(info.TrianglesShown < info.HighTriangles);
            Assert.True(info.TrianglesShown > single.TrianglesShown);
        }

        [Fact]
        public void DistantRootsDropLodAndDifferingRootsReportMultiple()
        {
            var near = Prim(1, 0, new Vector3(10, 10, 10), Vector3.One);
            var far = Prim(2, 0, new Vector3(200, 200, 10), Vector3.One);
            var camera = new Vector3(10, 8, 10);
            var nearInfo = WorldObjectWeights.Compute(Scene(near, far), [near.Id], camera, MathF.PI / 3f, 1280, 720, 1.125f);
            var farInfo = WorldObjectWeights.Compute(Scene(near, far), [far.Id], camera, MathF.PI / 3f, 1280, 720, 1.125f);
            var both = WorldObjectWeights.Compute(Scene(near, far), [near.Id, far.Id], camera, MathF.PI / 3f, 1280, 720, 1.125f);

            Assert.Equal(3, nearInfo.Lod);
            Assert.True(farInfo.Lod < 3);
            Assert.Equal(-1, both.Lod);
            Assert.Equal(2, both.Roots);
        }

        [Fact]
        public void PixelAreaFollowsTheOfficialEstimateAndCapsAtTheScreen()
        {
            var root = Prim(1, 0, new Vector3(0, 10, 0), new Vector3(2, 1, 0.5f));
            const double ratio = 720.0;
            // range = 10 - 0.25; pixels/m = 720 / 9.75; area = (ppm*2)*(ppm*1).
            var expected = (ratio / 9.75 * 2) * (ratio / 9.75 * 1);
            Assert.Equal(expected, WorldObjectWeights.PixelArea(root, Vector3.Zero, ratio, 1e9), 3);
            Assert.Equal(1280.0 * 720, WorldObjectWeights.PixelArea(root, new Vector3(0, 10, 0), ratio, 1280.0 * 720));
        }

        [Fact]
        public void LandCapacityCapsTheParcelTotalByTheRegionMaxTasks()
        {
            Assert.Equal((120, 15000), ObjectWeightsViewModel.LandCapacity(120, 22500, 15000));
            Assert.Equal((120, 351), ObjectWeightsViewModel.LandCapacity(120, 351, 15000));
            Assert.Equal((5, 900), ObjectWeightsViewModel.LandCapacity(5, 900, 0));
        }
    }
}
