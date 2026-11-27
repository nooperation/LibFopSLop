using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CachedObjectUpdatesRequestUnknownFullStateOnceAndTrackResolvedIds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 105, CachedUpdate(50, 51, 43), PacketFlags.None);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)2, request.Body[32]);
                Assert.Equal((byte)0, request.Body[33]);
                Assert.Equal(50u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
                Assert.Equal((byte)0, request.Body[38]);
                Assert.Equal(51u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(39)));

                var resolved = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(50, resolved, position + Vector3.UnitX, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 107, CachedUpdate(50, 51, 52), PacketFlags.None);
                var second = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)1, second.Body[32]);
                Assert.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(second.Body.AsSpan(34)));

                grid.Simulator.Send(MessageId.KillObject, 108, KilledObjectBody(52), PacketFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 109, CachedUpdate(52, 51), PacketFlags.None);
                var third = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)1, third.Body[32]);
                Assert.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(third.Body.AsSpan(34)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CachedObjectUpdateRequestsAreBatchedAtTheWireLimit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var localIds = Enumerable.Range(100, 65).Select(index => (uint)index).ToArray();
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 104, CachedUpdate(localIds), PacketFlags.None);
                var first = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)64, first.Body[32]);
                Assert.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(first.Body.AsSpan(34)));
                var last = 33 + 63 * 5;
                Assert.Equal(163u, BinaryPrimitives.ReadUInt32LittleEndian(first.Body.AsSpan(last + 1)));
                var second = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)1, second.Body[32]);
                Assert.Equal(164u, BinaryPrimitives.ReadUInt32LittleEndian(second.Body.AsSpan(34)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MalformedCachedObjectUpdatesAreIgnored()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var malformed = CachedUpdate(99);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 104, [.. malformed, 0], PacketFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 105, CachedUpdate(60), PacketFlags.None);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal((byte)1, request.Body[32]);
                Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void CachedObjectUpdateReaderValidatesRegionCountAndLength()
        {
            Assert.True(SimMessages.TryReadCachedObjectIds(CachedUpdate(7, 8), GridFixture.RegionHandle, out var ids));
            Assert.Equal(new[] { 7u, 8u }, ids);
            Assert.False(SimMessages.TryReadCachedObjectIds(CachedUpdate(7), GridFixture.RegionHandle + 1, out _));
            var malformed = CachedUpdate(7);
            Assert.False(SimMessages.TryReadCachedObjectIds(malformed[..^1], GridFixture.RegionHandle, out _));
        }

        private static byte[] KilledObjectBody(uint localId)
        {
            var body = new byte[5];
            body[0] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), localId);
            return body;
        }

        private static byte[] CachedUpdate(params uint[] localIds)
        {
            const int CachedRowSize = 3 * sizeof(uint);
            var body = new byte[11 + localIds.Length * CachedRowSize];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = checked((byte)localIds.Length);
            for (var index = 0; index < localIds.Length; index++)
            {
                var offset = 11 + index * CachedRowSize;
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), localIds[index]);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 4), 0x1234u + (uint)index);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 8), 0);
            }

            return body;
        }
    }
}
