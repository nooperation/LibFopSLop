using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldSurfaceMaterialInternerTests
    {
        [Fact]
        public void AChangeToAllFacesIsMadeOnceAndSharedByEveryObject()
        {
            var face = WorldSurfaceMaterialInterner.Intern(new WorldSurfaceMaterial { TextureId = Guid.NewGuid() });
            var changes = 0;
            WorldSurfaceMaterial Change(WorldSurfaceMaterial material, int _)
            {
                changes++;
                return material with { Glow = 0.25f };
            }

            var first = WorldSurfaceMaterialInterner.Map([face, face, face], Change);
            var second = WorldSurfaceMaterialInterner.Map([face, face], Change);

            Assert.Equal(2, changes);
            Assert.All(first.Concat(second), material => Assert.Same(first[0], material));
            Assert.Equal(0.25f, first[0].Glow);
        }

        [Fact]
        public void AFaceWithItsOwnChangeDoesNotSpreadIt()
        {
            var face = WorldSurfaceMaterialInterner.Intern(new WorldSurfaceMaterial { TextureId = Guid.NewGuid() });

            var changed = WorldSurfaceMaterialInterner.Map(
                [face, face, face, face],
                (material, index) => material with { Glow = index == 1 ? 1f : 0.5f },
                index => index == 1);

            Assert.Equal([0.5f, 1f, 0.5f, 0.5f], changed.Select(material => material.Glow));
        }
    }
}
