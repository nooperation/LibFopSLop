using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class SimThrottleTests
    {
        [Fact]
        public void DefaultThrottleKeepsTheViewerChannelSplit()
        {
            var body = SimMessages.Throttle(7, Guid.NewGuid(), Guid.NewGuid());

            var rates = ReadRates(body);

            Assert.Equal(new[] { 300f, 220f, 44f, 44f, 1006f, 1006f, 380f }, rates);
        }

        [Fact]
        public void ThrottleScalesChannelSharesToTheConfiguredBandwidth()
        {
            var body = SimMessages.Throttle(7, Guid.NewGuid(), Guid.NewGuid(), 1500);

            var rates = ReadRates(body);

            Assert.Equal(150f, rates[0], 3);
            Assert.Equal(110f, rates[1], 3);
            Assert.Equal(22f, rates[2], 3);
            Assert.Equal(22f, rates[3], 3);
            Assert.Equal(503f, rates[4], 3);
            Assert.Equal(503f, rates[5], 3);
            Assert.Equal(190f, rates[6], 3);
            Assert.Equal(1500f, rates.Sum(), 1);
        }

        [Fact]
        public void ThrottleRejectsNonPositiveBandwidth()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => SimMessages.Throttle(7, Guid.NewGuid(), Guid.NewGuid(), 0));
        }

        private static float[] ReadRates(byte[] body)
        {
            Assert.Equal(7 * sizeof(float), body[40]);
            var rates = new float[7];
            for (var index = 0; index < rates.Length; index++)
            {
                rates[index] = BinaryPrimitives.ReadSingleLittleEndian(body.AsSpan(41 + index * sizeof(float))) / 1024f;
            }

            return rates;
        }
    }
}
