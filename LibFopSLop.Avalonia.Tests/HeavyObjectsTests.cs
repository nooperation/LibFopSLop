using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class HeavyObjectsTests
    {
        private static readonly Guid s_shared = Guid.Parse("10000000-0000-0000-0000-000000000001");
        private static readonly Guid s_ownA = Guid.Parse("10000000-0000-0000-0000-000000000002");
        private static readonly Guid s_ownB = Guid.Parse("10000000-0000-0000-0000-000000000003");
        private static readonly Guid s_worn = Guid.Parse("10000000-0000-0000-0000-000000000004");

        private static readonly Dictionary<Guid, long> s_bytes = new() { [s_shared] = 1000, [s_ownA] = 100, [s_ownB] = 10, [s_worn] = 1 };

        private static Guid IdOf(uint localId) => Guid.Parse($"00000000-0000-0000-0000-{localId:D12}");

        private static WorldSceneObject Prim(uint localId, uint parent, Vector3 position, WorldPrimitiveShape shape, params Guid[] textures) =>
            new(IdOf(localId), localId, parent, position, Quaternion.Identity, Vector3.One, shape, Vector4.One)
            {
                FaceMaterials = [.. textures.Select(static id => new WorldSurfaceMaterial { TextureId = id })],
            };

        private static IReadOnlyList<HeavyObject> Measure(IReadOnlySet<Guid> hidden, params WorldSceneObject[] objects) => HeavyObjects.Measure(
            new WorldSceneSnapshot(
                1,
                1,
                objects,
                [],
                new Dictionary<Guid, WorldTextureAsset>(),
                new WorldTerrainMaterial([], [0f, 0f, 0f, 0f], [0f, 0f, 0f, 0f])),
            s_bytes,
            hidden,
            Vector3.Zero,
            20f,
            1f);

        [Fact]
        public void AddsPartsToTheirObjectAndLeavesOutAvatarsAndWhatTheyWear()
        {
            var measured = Measure(
                new HashSet<Guid>(),
                Prim(1, 0, new Vector3(3, 4, 0), WorldPrimitiveShape.Box, s_shared, s_ownA, s_ownA),
                Prim(2, 1, Vector3.UnitX, WorldPrimitiveShape.Box, s_shared, s_ownB),
                Prim(3, 0, Vector3.Zero, WorldPrimitiveShape.Avatar),
                Prim(4, 3, Vector3.Zero, WorldPrimitiveShape.Box, s_worn),
                Prim(5, 0, Vector3.Zero, WorldPrimitiveShape.Tree));
            var item = Assert.Single(measured);
            Assert.Equal(IdOf(1), item.Id);
            Assert.Equal(2, item.Parts);
            Assert.Equal(3, item.Textures);
            Assert.Equal(1110, item.TextureBytes);
            Assert.Equal(1110, item.OwnTextureBytes);
            Assert.Equal(5f, item.Distance);
            Assert.True(item.Triangles >= 24);
        }

        [Fact]
        public void ATextureShownElsewhereIsNotFreedByHiding()
        {
            var a = Prim(1, 0, Vector3.UnitX, WorldPrimitiveShape.Box, s_shared, s_ownA, s_worn);
            var b = Prim(2, 0, Vector3.UnitY, WorldPrimitiveShape.Box, s_shared, s_ownB);
            var avatar = Prim(3, 0, Vector3.Zero, WorldPrimitiveShape.Avatar);
            var hat = Prim(4, 3, Vector3.Zero, WorldPrimitiveShape.Box, s_worn);
            var measured = Measure(new HashSet<Guid>(), hat, a, b, avatar).ToDictionary(static item => item.Id);
            Assert.Equal(1101, measured[a.Id].TextureBytes);
            Assert.Equal(100, measured[a.Id].OwnTextureBytes);
            Assert.Equal(10, measured[b.Id].OwnTextureBytes);

            // With the other object hidden, the shared one is its own
            Assert.Equal(1010, Assert.Single(Measure(new HashSet<Guid> { a.Id }, a, b)).OwnTextureBytes);
        }

        [Fact]
        public void WhatIsBeyondTheDrawDistanceIsNotDrawnButKeepsItsTextures()
        {
            var item = Assert.Single(Measure(new HashSet<Guid>(), Prim(1, 0, new Vector3(30, 0, 0), WorldPrimitiveShape.Box, s_ownA)));
            Assert.Equal(0, item.Triangles);
            Assert.Equal(100, item.OwnTextureBytes);
        }

        [Fact]
        public void PutsTheHeaviestFirstAndLeavesOutWhatWeighsNothing()
        {
            HeavyObject[] items =
            [
                new(IdOf(1), default, 9, 1, 5, 1, 70, 0),
                new(IdOf(2), default, 3, 1, 5, 1, 50, 50),
                new(IdOf(3), default, 1, 1, 9, 1, 60, 20),
            ];
            Assert.Equal([IdOf(2), IdOf(3)], HeavyObjects.Heaviest(items, HeavyObjectOrder.OwnTextures, 10).Select(static item => item.Id));
            Assert.Equal([IdOf(1), IdOf(3)], HeavyObjects.Heaviest(items, HeavyObjectOrder.Textures, 2).Select(static item => item.Id));
            Assert.Equal([IdOf(3), IdOf(2), IdOf(1)], HeavyObjects.Heaviest(items, HeavyObjectOrder.Triangles, 10).Select(static item => item.Id));
        }
    }
}
