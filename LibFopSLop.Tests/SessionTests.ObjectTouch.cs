using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task MenuTouchQueuesUnreliableStartAndEndWithUnknownSurfaceAndFreshLocalId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var touches = client.Subscribe<ObjectTouchRequestedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var touchReader = touches.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var request = client.Objects.RequestTouchAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(47, s_objectId, new Vector3(120, 130, 25), ObjectFlags.HandlesTouch));
                var start = await grid.Simulator.ExpectAsync(MessageId.ObjectGrab, token);
                var end = await grid.Simulator.ExpectAsync(MessageId.ObjectDeGrab, token);
                await request;
                Assert.False((start.Flags & PacketFlags.Reliable) != 0);
                Assert.False((end.Flags & PacketFlags.Reliable) != 0);
                Assert.False((end.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(start.Sequence + 1, end.Sequence);
                const int AgentDataSize = 32;
                const int LocalIdSize = sizeof(uint);
                const int VectorSize = 12;
                Assert.Equal(113, start.Body.Length);
                Assert.Equal(101, end.Body.Length);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(start.Body.AsSpan(AgentDataSize)));
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(end.Body.AsSpan(AgentDataSize)));
                var startSurface = AgentDataSize + LocalIdSize + VectorSize;
                var endSurface = AgentDataSize + LocalIdSize;
                Assert.Equal(start.Body.AsSpan(startSurface).ToArray(), end.Body.AsSpan(endSurface).ToArray());
                Assert.Equal(1, start.Body[startSurface]);
                var uv = startSurface + 1;
                Assert.Equal(-1f, BitConverter.ToSingle(start.Body, uv));
                Assert.Equal(-1f, BitConverter.ToSingle(start.Body, uv + sizeof(float)));
                var faceIndex = uv + 2 * VectorSize;
                Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(start.Body.AsSpan(faceIndex)));
                await ExpectEventAsync<ObjectTouchRequestedEvent>(touchReader, item => item.ObjectId == s_objectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task TouchCarriesCallerSuppliedSurfaceInfoToScripts()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var surface = new TouchSurfaceInfo(
                    new Vector3(0.25f, 0.75f, 0),
                    new Vector3(0.1f, 0.2f, 0.3f),
                    3,
                    new Vector3(120.5f, 130.25f, 25.75f),
                    new Vector3(0, 0, 1),
                    new Vector3(1, 0, 0));
                var request = client.Objects.RequestTouchAsync(s_objectId, surface, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(47, s_objectId, new Vector3(120, 130, 25), ObjectFlags.HandlesTouch));
                var start = await grid.Simulator.ExpectAsync(MessageId.ObjectGrab, token);
                var end = await grid.Simulator.ExpectAsync(MessageId.ObjectDeGrab, token);
                await request;
                const int AgentDataSize = 32;
                const int LocalIdSize = sizeof(uint);
                const int VectorSize = 12;
                Assert.Equal(113, start.Body.Length);
                Assert.Equal(101, end.Body.Length);
                var startSurface = AgentDataSize + LocalIdSize + VectorSize;
                var endSurface = AgentDataSize + LocalIdSize;
                Assert.Equal(start.Body.AsSpan(startSurface).ToArray(), end.Body.AsSpan(endSurface).ToArray());
                Assert.Equal(1, start.Body[startSurface]);
                var uv = startSurface + 1;
                Assert.Equal(0.25f, BitConverter.ToSingle(start.Body, uv));
                Assert.Equal(0.75f, BitConverter.ToSingle(start.Body, uv + sizeof(float)));
                Assert.Equal(0f, BitConverter.ToSingle(start.Body, uv + 2 * sizeof(float)));
                var st = uv + VectorSize;
                Assert.Equal(0.1f, BitConverter.ToSingle(start.Body, st));
                Assert.Equal(0.2f, BitConverter.ToSingle(start.Body, st + sizeof(float)));
                Assert.Equal(0.3f, BitConverter.ToSingle(start.Body, st + 2 * sizeof(float)));
                var faceIndex = st + VectorSize;
                Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(start.Body.AsSpan(faceIndex)));
                var position = faceIndex + sizeof(int);
                Assert.Equal(120.5f, BitConverter.ToSingle(start.Body, position));
                Assert.Equal(130.25f, BitConverter.ToSingle(start.Body, position + sizeof(float)));
                Assert.Equal(25.75f, BitConverter.ToSingle(start.Body, position + 2 * sizeof(float)));
                var binormal = position + 2 * VectorSize;
                Assert.Equal(1f, BitConverter.ToSingle(start.Body, binormal));
                Assert.Equal(0f, BitConverter.ToSingle(start.Body, binormal + sizeof(float)));
                Assert.Equal(0f, BitConverter.ToSingle(start.Body, binormal + 2 * sizeof(float)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
