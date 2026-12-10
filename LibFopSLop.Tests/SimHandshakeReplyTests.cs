using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class SimHandshakeReplyTests
    {
        [Fact]
        public void HandshakeFlagsAdvertiseTheObjectCacheOnlyWhenItHasEntries()
        {
            var agent = Guid.NewGuid();
            var session = Guid.NewGuid();

            var empty = SimMessages.HandshakeReply(agent, session);
            var cached = SimMessages.HandshakeReply(agent, session, hasCachedObjects: true);

            // Empty: bit 1 (empty cache) + bit 2 (self appearance). Cached: bit 0 (probe) + bit 2.
            Assert.Equal(0x06u, BinaryPrimitives.ReadUInt32LittleEndian(empty.AsSpan(32)));
            Assert.Equal(0x05u, BinaryPrimitives.ReadUInt32LittleEndian(cached.AsSpan(32)));
        }
    }
}
