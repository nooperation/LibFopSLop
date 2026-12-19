using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldSceneLocalIdsTests
    {
        private const ulong Current = 0x0003E500_0003EA00;
        private const ulong Neighbour = 0x0003E400_0003EA00;

        [Fact]
        public void CurrentRegionObjectsKeepTheirSimulatorId()
        {
            var ids = new WorldSceneLocalIds();

            Assert.Equal(1581u, ids.Map(Current, 1581, Current));
            Assert.Equal(0u, ids.Map(Current, 0, Current));
        }

        [Fact]
        public void TheSameNumberInTwoRegionsMapsToTwoSceneIds()
        {
            var ids = new WorldSceneLocalIds();

            var own = ids.Map(Current, 1582, Current);
            var neighbour = ids.Map(Neighbour, 1582, Current);

            Assert.NotEqual(own, neighbour);
            Assert.Equal(neighbour, ids.Map(Neighbour, 1582, Current));
        }

        [Fact]
        public void ANeighbourChildResolvesItsOwnRegionsParent()
        {
            var ids = new WorldSceneLocalIds();
            ids.Map(Current, 1582, Current);

            // The child arrives before its parent: the parent id it is given must be the one the
            // parent later receives.
            var childParent = ids.Map(Neighbour, 1582, Current);
            var parent = ids.Map(Neighbour, 1582, Current);

            Assert.Equal(parent, childParent);
            Assert.NotEqual(1582u, parent);
        }

        [Fact]
        public void MappingsSurviveABorderCrossing()
        {
            var ids = new WorldSceneLocalIds();
            var own = ids.Map(Current, 7, Current);
            var neighbour = ids.Map(Neighbour, 7, Current);

            // After walking into the neighbour, both regions' objects keep their scene ids.
            Assert.Equal(own, ids.Map(Current, 7, Neighbour));
            Assert.Equal(neighbour, ids.Map(Neighbour, 7, Neighbour));
        }

        [Fact]
        public void ACurrentRegionIdAlreadyTakenBySyntheticAllocationIsRemapped()
        {
            var ids = new WorldSceneLocalIds();
            var synthetic = ids.Map(Neighbour, 5, Current);

            var own = ids.Map(Current, synthetic, Current);

            Assert.NotEqual(synthetic, own);
        }

        [Fact]
        public void RetainRegionsReleasesDroppedRegionIds()
        {
            var ids = new WorldSceneLocalIds();
            ids.Map(Current, 9, Current);
            ids.Map(Neighbour, 9, Current);

            ids.RetainRegions(handle => handle == Current);

            Assert.Equal(1, ids.RegionCount);
            Assert.Equal(1, ids.MappedCount);
            Assert.True(ids.TryGet(Current, 9, out var kept));
            Assert.Equal(9u, kept);
            Assert.False(ids.TryGet(Neighbour, 9, out _));
        }

        [Fact]
        public void AnAvatarThatChangedRegionKeepsItsSceneIdForItsNewSimulatorId()
        {
            var ids = new WorldSceneLocalIds();
            var avatar = ids.Map(Current, 40, Current);

            var crossed = ids.MapPreferring(Neighbour, 900, Current, avatar);

            Assert.Equal(avatar, crossed);
            // Attachments from the new region name the new simulator id as their parent.
            Assert.Equal(avatar, ids.Map(Neighbour, 900, Current));
            Assert.Equal(avatar, ids.Map(Current, 40, Current));
        }

        [Fact]
        public void MapPreferringKeepsAnExistingMappingAndIgnoresUnknownPreferences()
        {
            var ids = new WorldSceneLocalIds();
            var mapped = ids.Map(Neighbour, 900, Current);
            var other = ids.Map(Current, 40, Current);

            Assert.Equal(mapped, ids.MapPreferring(Neighbour, 900, Current, other));
            Assert.Equal(41u, ids.MapPreferring(Current, 41, Current, 12345));
        }

        [Fact]
        public void RetainRegionsKeepsAnIdSharedWithAKeptRegion()
        {
            var ids = new WorldSceneLocalIds();
            var avatar = ids.Map(Neighbour, 40, Current);
            ids.MapPreferring(Current, 900, Current, avatar);

            ids.RetainRegions(handle => handle == Current);

            // The shared id is still in use, so a new object cannot be given it.
            var next = ids.Map(Neighbour, 41, Current);
            Assert.NotEqual(avatar, next);
            Assert.True(ids.TryGet(Current, 900, out var kept));
            Assert.Equal(avatar, kept);
        }
    }
}
