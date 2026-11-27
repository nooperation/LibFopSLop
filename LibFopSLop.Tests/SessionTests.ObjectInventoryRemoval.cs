using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ObjectInventoryRemovalRequiresExistingItemAndReadbackNotAck(bool exists)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000001");
            var siblingId = new Guid("12340000-0000-0000-0000-000000000002");
            var item = TaskInventoryItemXml(s_objectId, "lsltext");
            var sibling = item.Replace(itemId.ToString("D"), siblingId.ToString("D"));
            var readback = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            grid.TaskInventoryHandler = (_, ct) =>
            {
                if (++reads == 1)
                {
                    var contents = exists == true ? item + sibling : sibling;
                    return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{contents}</array></map></llsd>"));
                }

                return readback.Task.WaitAsync(ct);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var removals = client.Subscribe<ObjectInventoryItemRemovedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var removalReader = removals.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var removing = client.Objects.RemoveInventoryItemAsync(s_objectId, itemId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                if (exists == false)
                {
                    var error = await Assert.ThrowsAsync<ObjectException>(async () => await removing);
                    Assert.Equal("ObjectInventoryItemNotFound", error.Code);
                    return;
                }

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                const byte FreshLocalId = 47;
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(FreshLocalId, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                var packet = await grid.Simulator.ExpectAsync(MessageId.RemoveTaskInventory, token);
                const int GuidSize = 16;
                const int AgentDataSize = 2 * GuidSize;
                Assert.Equal(AgentDataSize + sizeof(uint) + GuidSize, packet.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(0, GuidSize), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(packet.Body.AsSpan(GuidSize, GuidSize), bigEndian: true));
                Assert.Equal(FreshLocalId, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(AgentDataSize)));
                Assert.Equal(itemId, new Guid(packet.Body.AsSpan(AgentDataSize + sizeof(uint), GuidSize), bigEndian: true));
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                grid.Simulator.Ack(107, packet.Sequence);
                Assert.False(removing.IsCompleted);
                readback.SetResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>2</integer><key>contents</key><array>{sibling}</array></map></llsd>"));
                var result = await removing;
                Assert.Equal(siblingId, Assert.Single(result.Items).Details.Item.Id);
                await ExpectEventAsync<ObjectInventoryItemRemovedEvent>(removalReader,
                    value => value.ObjectId == s_objectId && value.ItemId == itemId && value.InventorySerial == 2);
                Assert.Equal(2, reads);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
