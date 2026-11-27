using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(ObjectClickAction.Sit)]
        [InlineData(ObjectClickAction.Disabled)]
        [InlineData(ObjectClickAction.Buy)]
        public async Task ClickActionEditsRequireFreshLocalIdentityAndMatchingReadback(ObjectClickAction action)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var events = client.Subscribe<ObjectChangedEvent>();
            await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                Assert.Equal(ObjectClickAction.Touch, (await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true)).Object.ClickAction);
                var editing = client.Objects.SetClickActionAsync(s_objectId, action, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                if (action == ObjectClickAction.Buy)
                {
                    Assert.Equal("BuyClickActionRequiresSale", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectClickAction, token);
                Assert.Equal(38, packet.Body.Length);
                Assert.Equal(1, packet.Body[32]);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)));
                Assert.Equal((byte)action, packet.Body[37]);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                grid.Simulator.Ack(107, packet.Sequence);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.False(editing.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(47, s_objectId, position, ObjectFlags.None, clickAction: action));
                Assert.Equal(action, (await editing).ClickAction);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
