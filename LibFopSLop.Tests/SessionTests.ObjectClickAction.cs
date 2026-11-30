using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LinksetClickActionSendsEveryPrimInOnePacket()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var events = client.Subscribe<ObjectChangedEvent>();
            await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
            var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            try
            {
                await grid.ConnectAsync(client, token);
                var position = new Vector3(120, 130, 25);
                var flags = ObjectFlags.OwnedByYou | ObjectFlags.CanModify | ObjectFlags.CanMove;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, position, flags));
                var root = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.True((root.Object.Flags & ObjectFlags.CanModify) != 0);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105,
                    ObjectFull(44, childId, position + Vector3.UnitX, flags, parentLocalId: 43));
                var child = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == childId);
                Assert.Equal((43u, ObjectFlags.CanModify), (child.Object.ParentLocalId, child.Object.Flags & ObjectFlags.CanModify));

                var editing = client.Objects.SetLinksetClickActionAsync(s_objectId, ObjectClickAction.Sit, token);
                // RootBatchAsync refreshes each part's state with RequestMultipleObjects before sending.
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, position, flags));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107,
                    ObjectFull(44, childId, position + Vector3.UnitX, flags, parentLocalId: 43));

                var packet = await grid.Simulator.ExpectAsync(MessageId.ObjectClickAction, token);
                Assert.Equal(2, packet.Body[32]);
                var rows = new[]
                {
                    (BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)), packet.Body[37]),
                    (BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(38)), packet.Body[42]),
                };
                Assert.Equal(new[] { 43u, 44u }, rows.Select(row => row.Item1).Order());
                Assert.All(rows, row => Assert.Equal((byte)ObjectClickAction.Sit, row.Item2));
                grid.Simulator.Ack(108, packet.Sequence);

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(43, s_objectId, position, flags, clickAction: ObjectClickAction.Sit));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110,
                    ObjectFull(44, childId, position + Vector3.UnitX, flags, parentLocalId: 43, clickAction: ObjectClickAction.Sit));
                var updated = await editing;
                Assert.Equal(2, updated.Count);
                Assert.All(updated, snapshot => Assert.Equal(ObjectClickAction.Sit, snapshot.ClickAction));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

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
