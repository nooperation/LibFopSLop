using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldParcelBanLinesTests
    {
        [Fact]
        public void BitmapCellsArePackedLsbFirst()
        {
            var bitmap = WorldParcelBanLines.CreateBitmap(3, 2, 1, 1);
            var state = NewState(bitmap);

            Assert.True(state.IsBlocked(3, 2));
            Assert.False(state.IsBlocked(2, 2));
            Assert.False(state.IsBlocked(3, 3));
            // Cell (3,2) is bit 3 of byte index (2*64+3)/8 = 16, i.e. the 0x08 bit.
            Assert.Equal(0x08, bitmap[16]);
        }

        [Fact]
        public void OneBlockedCellProducesItsFourBoundaryEdges()
        {
            var segments = NewState(WorldParcelBanLines.CreateBitmap(5, 7, 1, 1)).ExtractSegments();

            Assert.Equal(4, segments.Count);
            Assert.Equal(2, segments.Count(segment => segment.Vertical == false));
            Assert.Equal(2, segments.Count(segment => segment.Vertical));
            // SOUTH segments sit on the cell's south edge and its north neighbour edge.
            Assert.Contains(segments, segment => segment is { Vertical: false, X1: 20f, Y1: 28f, X2: 24f, Y2: 28f });
            Assert.Contains(segments, segment => segment is { Vertical: false, X1: 20f, Y1: 32f, X2: 24f, Y2: 32f });
            // WEST segments sit on the west edge and its east neighbour edge.
            Assert.Contains(segments, segment => segment is { Vertical: true, X1: 20f, Y1: 28f, X2: 20f, Y2: 32f });
            Assert.Contains(segments, segment => segment is { Vertical: true, X1: 24f, Y1: 28f, X2: 24f, Y2: 32f });
        }

        [Fact]
        public void SharedEdgesBetweenBlockedCellsCancel()
        {
            // A 4x4 cell block (16 m) keeps only its perimeter: 4 edges per side.
            var segments = NewState(WorldParcelBanLines.CreateBitmap(0, 0, 4, 4)).ExtractSegments();
            Assert.Equal(16, segments.Count);
            Assert.Equal(8, segments.Count(segment => segment.Vertical == false));
            Assert.Equal(8, segments.Count(segment => segment.Vertical));

            // A two-cell horizontal run has four horizontal and two vertical edges.
            var pair = NewState(WorldParcelBanLines.CreateBitmap(10, 10, 2, 1)).ExtractSegments();
            Assert.Equal(6, pair.Count);
            Assert.DoesNotContain(pair, segment => segment is { Vertical: true, X1: 44f });
        }

        [Fact]
        public void EmptyBitmapHasNoSegments()
        {
            var state = NewState(new byte[(WorldParcelBanLines.GridEdge * WorldParcelBanLines.GridEdge) / 8]);

            Assert.Empty(state.ExtractSegments());
        }

        [Fact]
        public void ProximityModeShowsEachReplyForOneSecond()
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var incoming = NewState(WorldParcelBanLines.CreateBitmap(1, 1, 2, 2));

            var shown = WorldParcelBanLines.OnCollisionReply(WorldBanLinesMode.OnProximity, null, incoming, now);

            Assert.NotNull(shown);
            Assert.Equal(WorldParcelBanLines.ProximityVisibleSeconds, shown!.DurationSeconds);
            Assert.True(shown.IsVisibleAt(now));
            Assert.False(shown.IsVisibleAt(now + (2 * System.Diagnostics.Stopwatch.Frequency)));
        }

        [Fact]
        public void CollisionModeWaitsForTheRefusedEntryAlert()
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var incoming = NewState(WorldParcelBanLines.CreateBitmap(1, 1, 2, 2));

            // A collision reply alone only stores the segments.
            Assert.Null(WorldParcelBanLines.OnCollisionReply(WorldBanLinesMode.OnCollision, null, incoming, now));

            var shown = WorldParcelBanLines.OnEntryRefused(WorldBanLinesMode.OnCollision, null, incoming, now);
            Assert.NotNull(shown);
            Assert.Equal(WorldParcelBanLines.VisibleSeconds, shown!.DurationSeconds);
            Assert.True(shown.IsVisibleAt(now + (9 * System.Diagnostics.Stopwatch.Frequency)));

            // A later reply while the walls are up swaps the segments but keeps the alert's timer.
            var later = now + System.Diagnostics.Stopwatch.Frequency;
            var updated = NewState(WorldParcelBanLines.CreateBitmap(5, 5, 1, 1));
            var refreshed = WorldParcelBanLines.OnCollisionReply(WorldBanLinesMode.OnCollision, shown, updated, later);
            Assert.Same(updated.Bitmap, refreshed!.Bitmap);
            Assert.Equal(now, refreshed.ReceivedTimestamp);
        }

        [Fact]
        public void HideModeNeverDraws()
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var incoming = NewState(WorldParcelBanLines.CreateBitmap(1, 1, 2, 2));

            Assert.Null(WorldParcelBanLines.OnCollisionReply(WorldBanLinesMode.Hide, null, incoming, now));
            Assert.Null(WorldParcelBanLines.OnEntryRefused(WorldBanLinesMode.Hide, null, incoming, now));
        }

        [Theory]
        [InlineData("Cannot enter parcel, you are not on the access list.", "", true)]
        [InlineData("", "RegionEntryAccessBlocked", true)]
        [InlineData("", "LandBuyAccessBlocked", true)]
        [InlineData("Region restarting", "RegionRestartMinutes", false)]
        public void EntryRefusedAlertsMatchTheOfficialTriggers(string message, string name, bool expected)
        {
            var names = name.Length == 0 ? Array.Empty<string>() : new[] { name };

            Assert.Equal(expected, WorldParcelBanLines.IsEntryRefusedAlert(message, names));
        }

        private static WorldParcelBanLines NewState(byte[] bitmap)
        {
            return new WorldParcelBanLines(
                bitmap,
                System.Numerics.Vector3.Zero,
                Banned: false,
                UsePassList: false,
                ReceivedTimestamp: 0);
        }
    }
}
