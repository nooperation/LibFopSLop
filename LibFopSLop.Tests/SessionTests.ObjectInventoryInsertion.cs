using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("Object", "Object", true)]
        [InlineData("Object", "Object 4", true)]
        [InlineData("Object", "Object 12", true)]
        [InlineData("Object", "Object4", false)]
        [InlineData("Object", "Object x", false)]
        [InlineData("Object", "Object ", false)]
        [InlineData("Object", "Other 1", false)]
        public void TaskCopyNamesAllowTheSimulatorsUniqueNumberSuffix(string expected, string actual, bool matches)
        {
            Assert.Equal(matches, ClientSession.TaskCopyNameMatches(expected, actual));
        }

        [Fact]
        public void TaskCopyDescriptionsTreatEmptyAsTheSimulatorDefault()
        {
            Assert.True(ClientSession.TaskCopyDescriptionMatches("", "(No Description)"));
            Assert.True(ClientSession.TaskCopyDescriptionMatches("Hat", "Hat"));
            Assert.False(ClientSession.TaskCopyDescriptionMatches("Hat", "(No Description)"));
        }

        [Theory]
        [InlineData(0x7fffffff, false)]
        [InlineData(0x2000, true)]
        public async Task PersonalInventoryItemIsInsertedIntoTaskContentsAndReadBack(int ownerMask, bool moves)
        {
            var peer = new SimulatorFixture();
            var itemId = Guid.Parse("12340000-0000-0000-0000-0000000000b1");
            var taskItemId = Guid.Parse("12340000-0000-0000-0000-0000000000b3");
            var assetId = Guid.Parse("12340000-0000-0000-0000-0000000000b2");
            var reads = 0;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/task-inventory")
                {
                    var inserted = Interlocked.Increment(ref reads) > 1;
                    var contents = inserted ? WithMask(InsertableItemXml(taskItemId, s_objectId, assetId)) : "";
                    return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>{(inserted ? 2 : 1)}</integer><key>contents</key><array>{contents}</array></map></llsd>"));
                }

                if (path == ManagementItemPath(itemId))
                {
                    return Task.FromResult(GridFixture.Ok("<llsd>" + WithMask(InsertableItemXml(itemId, s_managementFolder, assetId)) + "</llsd>"));
                }

                return Task.FromResult(ManagementOrdinaryFolder(request));
            }, async (client, token) =>
            {
                var incoming = 210u;
                using var changes = client.Subscribe<ObjectChangedEvent>();
                using var all = client.Subscribe<ClientEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                var inserting = client.Objects.InsertInventoryItemAsync(s_objectId, itemId, token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));

                var packet = await peer.ExpectAsync(MessageId.UpdateTaskInventory, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32)));
                Assert.Equal(itemId, new Guid(packet.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(packet.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(69, 16), bigEndian: true));
                Assert.Equal((byte)0, packet.Body[154]);
                Assert.Equal((byte)0, packet.Body[155]);
                peer.Ack(incoming++, packet.Sequence);

                var result = await inserting.WaitAsync(token);
                Assert.Equal(taskItemId, result.Details.Item.Id);
                Assert.Equal(s_objectId, result.Details.Item.ParentId);
                Assert.Equal(assetId, result.Details.AssetId);
                Assert.Equal("Inserted texture", result.Details.Item.Name);
                var removed = false;
                await foreach (var change in all.ReadAllAsync(token))
                {
                    removed |= change is InventoryItemRemovedEvent gone && gone.ItemId == itemId;
                    if (change is ObjectInventoryItemInsertedEvent)
                    {
                        break;
                    }
                }

                // The grid moves an item without the right to copy
                Assert.Equal(moves, removed);
            }, peer, taskInventory: true);

            string WithMask(string item) => item.Replace("<key>owner_mask</key><integer>2147483647</integer>", $"<key>owner_mask</key><integer>{ownerMask}</integer>");
        }

        [Fact]
        public async Task CallingCardsAndWornItemsCannotBeInserted()
        {
            var peer = new SimulatorFixture();
            var callingCard = Guid.Parse("12340000-0000-0000-0000-0000000000c1");
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(callingCard)
                    ? GridFixture.Ok("<llsd>" + InsertableItemXml(callingCard, s_managementFolder, Guid.Empty, assetType: "callcard", inventoryType: "callcard") + "</llsd>")
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                var incoming = 220u;
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                var inserting = client.Objects.InsertInventoryItemAsync(s_objectId, callingCard, token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                var error = await Assert.ThrowsAsync<ObjectException>(() => inserting);
                Assert.Equal("CallingCardTaskInsertionUnsupported", error.Code);
                Assert.Null(await peer.TryExpectAsync(MessageId.UpdateTaskInventory, TimeSpan.FromMilliseconds(200), token));
            }, peer, taskInventory: true);
        }

        private static string InsertableItemXml(Guid itemId, Guid parentId, Guid assetId, string assetType = "texture", string inventoryType = "texture")
        {
            return $"""
                <map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>name</key><string>Inserted texture</string><key>desc</key><string>Contents</string>
                <key>type</key><string>{assetType}</string><key>inv_type</key><string>{inventoryType}</string>
                <key>flags</key><integer>0</integer><key>asset_id</key><uuid>{assetId:D}</uuid>
                <key>created_at</key><integer>123</integer>
                <key>sale_info</key><map><key>sale_type</key><string>not</string><key>sale_price</key><integer>0</integer></map>
                <key>permissions</key><map><key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>group_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>base_mask</key><integer>2147483647</integer><key>owner_mask</key><integer>2147483647</integer>
                <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer>
                <key>next_owner_mask</key><integer>57344</integer></map></map>
                """;
        }
    }
}
