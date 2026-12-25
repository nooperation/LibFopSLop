using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ArrivalTrackerTests
    {
        private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly Guid Ann = Guid.Parse("00000000-0000-0000-0000-000000000001");
        private static readonly Guid Bob = Guid.Parse("00000000-0000-0000-0000-000000000002");
        private readonly ArrivalTracker _tracker = new();

        private IReadOnlyList<ArrivalTracker.Change> At(int second, ArrivalAlertRange range, ulong region, params ArrivalTracker.Person[] people)
        {
            return _tracker.Update(Start.AddSeconds(second), range, region, people);
        }

        [Fact]
        public void PeopleAlreadyThere_AreNotReported_LaterOnesAre()
        {
            Assert.Empty(At(0, ArrivalAlertRange.ChatRange, 1, new ArrivalTracker.Person(Ann, 5, true)));
            Assert.Equal(
                [new ArrivalTracker.Change(Bob, true)],
                At(20, ArrivalAlertRange.ChatRange, 1, new ArrivalTracker.Person(Ann, 5, true), new ArrivalTracker.Person(Bob, 19, true)));
        }

        [Fact]
        public void SomeoneAtTheEdge_IsReportedOnce()
        {
            At(0, ArrivalAlertRange.ChatRange, 1);
            Assert.Single(At(20, ArrivalAlertRange.ChatRange, 1, new ArrivalTracker.Person(Ann, 19.5, true)));
            Assert.Empty(At(21, ArrivalAlertRange.ChatRange, 1, new ArrivalTracker.Person(Ann, 21, true)));
            Assert.Empty(At(22, ArrivalAlertRange.ChatRange, 1, new ArrivalTracker.Person(Ann, 19.5, true)));
            Assert.Equal([new ArrivalTracker.Change(Ann, false)], At(23, ArrivalAlertRange.ChatRange, 1, new ArrivalTracker.Person(Ann, 25, true)));
        }

        [Fact]
        public void RegionRange_IgnoresNeighborsAndDistance_AndSettlesAfterARegionChange()
        {
            At(0, ArrivalAlertRange.Region, 1);
            Assert.Empty(At(20, ArrivalAlertRange.Region, 1, new ArrivalTracker.Person(Ann, 10, false)));
            Assert.Single(At(21, ArrivalAlertRange.Region, 1, new ArrivalTracker.Person(Ann, 200, true)));
            Assert.Empty(At(22, ArrivalAlertRange.Region, 2, new ArrivalTracker.Person(Bob, 10, true)));
            Assert.Empty(At(30, ArrivalAlertRange.Region, 2, new ArrivalTracker.Person(Bob, 10, true), new ArrivalTracker.Person(Ann, 10, true)));
        }

        [Fact]
        public void Off_ReportsNothing()
        {
            Assert.Empty(At(0, ArrivalAlertRange.Off, 1, new ArrivalTracker.Person(Ann, 5, true)));
        }
    }
}
