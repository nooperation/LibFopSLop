using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Tests
{
    public sealed class CircuitLossTrackerTests
    {
        private static readonly TimeSpan Ping = TimeSpan.FromMilliseconds(100);

        [Fact]
        public void InOrderPacketsAreNeverLost()
        {
            var tracker = new CircuitLossTracker();
            for (uint sequence = 10; sequence < 110; sequence++)
            {
                tracker.Observe(sequence, false, TimeSpan.Zero);
            }

            tracker.Expire(TimeSpan.FromSeconds(10), Ping);
            Assert.Equal((100L, 0L, 0), (tracker.PacketsIn, tracker.PacketsLost, tracker.PotentiallyLost));
        }

        [Fact]
        public void GapsCountAsLostOnlyAfterTheTimeoutAndLateArrivalsRecover()
        {
            var tracker = new CircuitLossTracker();
            tracker.Observe(1, false, TimeSpan.Zero);
            tracker.Observe(5, false, TimeSpan.Zero);           // 2, 3, 4 potentially lost
            Assert.Equal(3, tracker.PotentiallyLost);
            tracker.Observe(3, false, TimeSpan.FromMilliseconds(50)); // late arrival recovers 3

            tracker.Expire(TimeSpan.FromMilliseconds(1000), Ping);     // timeout 1.6 s (100 ms x 16): not yet
            Assert.Equal(0L, tracker.PacketsLost);
            tracker.Expire(TimeSpan.FromMilliseconds(1700), Ping);
            Assert.Equal(2L, tracker.PacketsLost);
            Assert.Equal(0, tracker.PotentiallyLost);
        }

        [Fact]
        public void ResendsAndOldDuplicatesDoNotOpenGaps()
        {
            var tracker = new CircuitLossTracker();
            tracker.Observe(100, false, TimeSpan.Zero);
            tracker.Observe(50, false, TimeSpan.Zero);  // old duplicate
            tracker.Observe(110, true, TimeSpan.Zero);  // a resend ahead does not mark a gap
            Assert.Equal(0, tracker.PotentiallyLost);
        }

        [Fact]
        public void SequenceWrapIsContinuous()
        {
            var tracker = new CircuitLossTracker();
            tracker.Observe(0x00FF_FFFE, false, TimeSpan.Zero);
            tracker.Observe(0x00FF_FFFF, false, TimeSpan.Zero);
            tracker.Observe(0, false, TimeSpan.Zero);
            tracker.Observe(2, false, TimeSpan.Zero);
            Assert.Equal(1, tracker.PotentiallyLost);
        }

        [Fact]
        public void PingDelayMeasuresTheRoundTripAndAverages()
        {
            var circuit = new ReliableCircuit();
            circuit.Ping(1, TimeSpan.FromSeconds(10));
            Assert.Equal(TimeSpan.FromMilliseconds(30), circuit.PingDelay(TimeSpan.FromSeconds(10.03)));  // in transit
            circuit.CompletePing(1, TimeSpan.FromSeconds(10.2));
            Assert.Equal(TimeSpan.FromMilliseconds(200), circuit.PingDelay(TimeSpan.FromSeconds(11)));
            circuit.Ping(2, TimeSpan.FromSeconds(15));
            circuit.CompletePing(2, TimeSpan.FromSeconds(15.1));
            // 0.8 * 200 + 0.2 * 100
            Assert.Equal(180, circuit.PingDelayAveraged(TimeSpan.FromSeconds(16)).TotalMilliseconds, 3);
        }
    }
}
