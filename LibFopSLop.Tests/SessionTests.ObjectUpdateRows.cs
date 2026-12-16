using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void ObjectUpdateRowsShareOneDecodeAndFallBackForOtherPackets()
        {
            var region = GridFixture.RegionHandle;
            var packet = new Packet(MessageId.ObjectUpdate, 7, ObjectFull(9, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None), 0, []);
            var rows = ObjectUpdateRows.Decode(packet, region);

            Assert.True(rows.TryGetObjects(packet, region, out var first));
            Assert.True(rows.TryGetObjects(packet, region, out var second));
            // Every observer receives the same decoded array instead of re-parsing the packet.
            Assert.Same(first, second);
            Assert.Equal(s_objectId, Assert.Single(first).Id);

            // A different packet instance (or region) is decoded on demand rather than served stale rows.
            var other = packet with { Body = ObjectFull(10, Guid.NewGuid(), Vector3.One, ObjectFlags.None) };
            Assert.True(rows.TryGetObjects(other, region, out var otherRows));
            Assert.Equal(10u, Assert.Single(otherRows).LocalId);
            Assert.True(default(ObjectUpdateRows).TryGetObjects(packet, region, out var undecoded));
            Assert.NotSame(first, undecoded);
            Assert.Equal(s_objectId, Assert.Single(undecoded).Id);

            // Terse deltas are not available from a full-update decode, and an undecodable body reports false.
            Assert.False(rows.TryGetDeltas(packet, region, out var deltas));
            Assert.Empty(deltas);
            var broken = new Packet(MessageId.ObjectUpdate, 8, [1, 2], 0, []);
            Assert.False(ObjectUpdateRows.Decode(broken, region).TryGetObjects(broken, region, out _));
        }
    }
}
