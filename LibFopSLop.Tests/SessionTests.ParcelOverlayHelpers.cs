using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void ParcelOverlayHelpersMatchTheViewerOwnershipAndLineFlags()
        {
            var cells = new byte[64 * 64];
            cells[1 * 64 + 1] = (byte)ParcelOwnershipCell.Self;
            cells[1 * 64 + 2] = (byte)ParcelOwnershipCell.Self | 0x40;
            cells[2 * 64 + 1] = (byte)ParcelOwnershipCell.Self | 0x80;
            cells[3 * 64 + 3] = (byte)ParcelOwnershipCell.Group | 0x20;
            var overlay = new ParcelOverlaySnapshot(GridFixture.RegionHandle, cells, 4, revision: 1);

            Assert.True(overlay.IsComplete);
            Assert.True(overlay.IsOwned(new Vector3(5, 5, 0)));
            Assert.False(overlay.IsOwned(new Vector3(45, 45, 0)));
            Assert.True(overlay.IsOwnedSelf(new Vector3(5, 5, 0)));
            Assert.True(overlay.IsOwnedGroup(new Vector3(13, 13, 0)));
            Assert.True(overlay.IsSoundLocal(new Vector3(13, 13, 0)));
            Assert.False(overlay.IsSoundLocal(new Vector3(5, 5, 0)));
            Assert.Equal(4f / (64 * 64), overlay.OwnedRatio);

            Assert.True(overlay.EncroachesOwned([(new Vector3(5, 5, 0), new Vector3(5, 5, 0))]));
            Assert.False(overlay.EncroachesOwned([(new Vector3(100, 100, 0), new Vector3(100, 100, 0))]));
            Assert.False(overlay.EncroachesOnUnowned([(new Vector3(5, 5, 0), new Vector3(5, 5, 0))]));
            Assert.True(overlay.EncroachesOnUnowned([(new Vector3(100, 100, 0), new Vector3(100, 100, 0))]));

            // A box spanning east over the next cell's west line, or north over the next row's south line, crosses parcels.
            Assert.True(overlay.EncroachesOnNearbyParcel([(new Vector3(5, 5, 0), new Vector3(9, 5, 0))]));
            Assert.True(overlay.EncroachesOnNearbyParcel([(new Vector3(5, 5, 0), new Vector3(5, 9, 0))]));
            Assert.False(overlay.EncroachesOnNearbyParcel([(new Vector3(5, 5, 0), new Vector3(5, 5, 0))]));
            Assert.True(overlay.EncroachesOnNearbyParcel([(new Vector3(253, 10, 0), new Vector3(260, 10, 0))]));
            Assert.Throws<ArgumentOutOfRangeException>(() => overlay.EncroachesOwned([(new Vector3(float.NaN, 0, 0), Vector3.Zero)]));
        }
    }
}
