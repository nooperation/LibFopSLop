using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void InventoryObjectRezEncodesViewerFieldsAndPermissionChecksumWithoutConsumingItem()
        {
            Guid Id(int value)
            {
                return Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
            }
            var item = new SimInventoryItem(Id(1), Id(2), Id(3), Id(4), Id(5), Id(6), Id(7), Id(8), 0x7FFFFFFF, 0xA000, 0x2000, 0x8000, 0xC000, 0x10, 2, 10, 123, "Copy", "", 6, 6);
            var body = SimMessages.RezInventoryObject(GridFixture.Agent, GridFixture.Session, Id(9), Vector3.One, new Vector3(2, 3, 4), false, item);
            Assert.Equal(268, body.Length);
            using var reader = new BinaryReader(new MemoryStream(body), Encoding.UTF8);
            Guid ReadId()
            {
                return new Guid(reader.ReadBytes(16), bigEndian: true);
            }
            Assert.Equal(GridFixture.Agent, ReadId());
            Assert.Equal(GridFixture.Session, ReadId());
            Assert.Equal(Id(9), ReadId());
            Assert.Equal(Guid.Empty, ReadId());
            Assert.False(reader.ReadBoolean());
            Assert.Equal(new[] { 1f, 1f, 1f, 2f, 3f, 4f }, Enumerable.Range(0, 6).Select(_ => reader.ReadSingle()));
            Assert.Equal(Guid.Empty, ReadId());
            Assert.False(reader.ReadBoolean());
            Assert.False(reader.ReadBoolean());
            Assert.False(reader.ReadBoolean());
            Assert.Equal(new uint[] { 0x10, 0x2000, 0x8000, 0xC000 }, Enumerable.Range(0, 4).Select(_ => reader.ReadUInt32()));
            Assert.Equal(Enumerable.Range(1, 5).Select(Id), Enumerable.Range(0, 5).Select(_ => ReadId()));
            Assert.Equal(new uint[] { 0x7FFFFFFF, 0xA000, 0x2000, 0x8000, 0xC000 }, Enumerable.Range(0, 5).Select(_ => reader.ReadUInt32()));
            Assert.False(reader.ReadBoolean());
            Assert.Equal(Guid.Empty, ReadId());
            Assert.Equal(6, reader.ReadByte());
            Assert.Equal(6, reader.ReadByte());
            Assert.Equal(0x10u, reader.ReadUInt32());
            Assert.Equal(2, reader.ReadByte());
            Assert.Equal(10, reader.ReadInt32());
            Assert.Equal("Copy\0", Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadByte())));
            Assert.Equal(new byte[] { 0 }, reader.ReadBytes(reader.ReadByte()));
            Assert.Equal(123, reader.ReadInt32());
            Assert.Equal(0xB20FA1CCu, reader.ReadUInt32());
            Assert.Equal(body.Length, reader.BaseStream.Position);

            var taskBody = SimMessages.RezInventoryObject(
                GridFixture.Agent,
                GridFixture.Session,
                Id(9),
                Vector3.One,
                new Vector3(2, 3, 4),
                false,
                item,
                removeItem: true,
                rezSelected: true,
                fromTaskId: Id(10));
            Assert.Equal(Id(10), new Guid(taskBody.AsSpan(48, 16), bigEndian: true));
            Assert.Equal(1, taskBody[106]);
            Assert.Equal(1, taskBody[107]);
        }

        [Theory]
        [InlineData("success")]
        [InlineData("reference")]
        [InlineData("reference-mismatch")]
        [InlineData("name-mismatch")]
        [InlineData("owner-mismatch")]
        [InlineData("retention")]
        [InlineData("timeout")]
        [InlineData("cancel")]
        public async Task InventoryObjectRezRequiresNewOwnedWorldRootAndRetainedInventory(string outcome)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var reads = 0;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem))
                {
                    var owner = outcome == "retention" && ++reads > 1 ? Guid.Empty : GridFixture.Agent;
                    return Task.FromResult(InventoryRezItem(owner));
                }
                return Task.FromResult(ManagementOrdinaryFolder(request));
            }, async (client, token) =>
            {
                using var events = client.Subscribe<InventoryObjectRezzedEvent>();
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var creating = client.Objects.RezInventoryAsync(s_managementItem, new InventoryObjectPlacement(new Vector3(120, 130, 25))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(120, 130, 30),
                }, cancellation.Token);
                var packet = await peer.ExpectAsync(MessageId.RezObject, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(20f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(85)));
                peer.Ack(110, packet.Sequence);
                peer.Send(MessageId.StartPingCheck, 111, [42, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(creating.IsCompleted);
                if (outcome == "timeout")
                {
                    // The 20 s creation wait is armed after the ping round trip; advancing before it exists never fires it.
                    await WaitForAsync(() => clock.HasOneShotTimer(TimeSpan.FromSeconds(20)), token);
                    clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("ObjectCreationTimeout", (await Assert.ThrowsAsync<ObjectException>(() => creating)).Code);
                    return;
                }
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => creating);
                    return;
                }
                var id = Guid.NewGuid();
                peer.Send(MessageId.ObjectUpdate, 112, ObjectFull(43, id, new Vector3(120, 130, 25), ObjectFlags.CreateSelected));
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                var properties = ObjectPropertiesBody(id, outcome == "owner-mismatch" ? Guid.Empty : GridFixture.Agent, outcome == "name-mismatch" ? "Other" : "Fixture");
                if (outcome is "reference" or "reference-mismatch")
                {
                    var reference = outcome == "reference" ? s_managementItem : Guid.NewGuid();
                    const int InventoryReferenceOffset = 1 + 4 * 16 + sizeof(ulong) + 5 * sizeof(uint) + sizeof(int) + sizeof(byte) + sizeof(int) + 3 * sizeof(byte) + sizeof(uint) + sizeof(short);
                    reference.TryWriteBytes(properties.AsSpan(InventoryReferenceOffset, 16), bigEndian: true, out _);
                }
                peer.Send(MessageId.ObjectProperties, 113, properties);
                var error = outcome switch
                {
                    "reference-mismatch" => "InventoryRezObjectReferenceMismatch",
                    "name-mismatch" => "InventoryRezObjectNameMismatch",
                    "owner-mismatch" => "CreatedObjectOwnershipMismatch",
                    "retention" => "InventoryObjectRezOriginalRetentionUnconfirmed",
                    _ => null,
                };
                if (error is not null)
                {
                    Assert.Equal(error, (await Assert.ThrowsAsync<ObjectException>(() => creating)).Code);
                    return;
                }
                Assert.Equal(id, (await creating.WaitAsync(token)).Id);
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.Equal(new InventoryObjectRezzedEvent(s_managementItem, id, outcome == "reference"), await ExpectEventAsync<InventoryObjectRezzedEvent>(reader, _ => true));
            }, peer, time: clock);
        }

        [Fact]
        public async Task RezFromNotecardSendsTheEmbeddedItemPermissionSlam()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var notecard = Guid.Parse("aaaa0000-0000-0000-0000-000000000051");
            var container = Guid.Parse("aaaa0000-0000-0000-0000-000000000052");
            var embedded = Guid.Parse("aaaa0000-0000-0000-0000-000000000053");
            var created = Guid.Parse("aaaa0000-0000-0000-0000-000000000054");
            try
            {
                await grid.ConnectAsync(client, token);
                var placement = new InventoryObjectPlacement(new Vector3(120, 130, 25))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(120, 130, 30),
                };
                var rezzing = client.Objects.RezFromNotecardAsync(notecard, container, embedded, 0x1234, 0x10, 0x20, 0x30, placement, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.RezObjectFromNotecard, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(173, packet.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(48, 16), bigEndian: true)); // FromTaskID
                Assert.Equal(0, packet.Body[64]); // BypassRaycast
                Assert.Equal(30f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(65 + 8)));
                Assert.Equal(0, packet.Body[105]); // RayEndIsIntersection
                Assert.Equal(0, packet.Body[106]); // RezSelected
                Assert.Equal(0, packet.Body[107]); // RemoveItem
                Assert.Equal(0x1234u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(108)));
                Assert.Equal(0x10u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(112)));
                Assert.Equal(0x20u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(116)));
                Assert.Equal(0x30u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(120)));
                Assert.Equal(notecard, new Guid(packet.Body.AsSpan(124, 16), bigEndian: true));
                Assert.Equal(container, new Guid(packet.Body.AsSpan(140, 16), bigEndian: true));
                Assert.Equal(1, packet.Body[156]);
                Assert.Equal(embedded, new Guid(packet.Body.AsSpan(157, 16), bigEndian: true));

                var position = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, created, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == created);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(created, GridFixture.Agent, "Fixture"));
                Assert.Equal(created, (await rezzing).Id);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("metadata", "InventoryObjectRezMissingBaseMask")]
        public async Task InventoryObjectRezRejectsUnsafeSourcesBeforeSending(string variant, string error)
        {
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem) ? InventoryRezItem(GridFixture.Agent, variant) : ManagementOrdinaryFolder(request)),
                async (client, token) =>
                {
                    Assert.Equal(error, (await Assert.ThrowsAsync<ObjectException>(() =>
                        client.Objects.RezInventoryAsync(s_managementItem, new InventoryObjectPlacement(new Vector3(120, 130, 25)), token))).Code);
                });
        }

        [Fact]
        public async Task InventoryObjectRezOfANonCopyableItemSetsRemoveItemAndSkipsRetention()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) =>
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                    ? Task.FromResult(InventoryRezItem(GridFixture.Agent, "no-copy"))
                    : Task.FromResult(ManagementOrdinaryFolder(request)),
                async (client, token) =>
                {
                    using var events = client.Subscribe<InventoryObjectRezzedEvent>();
                    var creating = client.Objects.RezInventoryAsync(s_managementItem, new InventoryObjectPlacement(new Vector3(120, 130, 25))
                    {
                        Placement = ObjectPlacement.Raycast,
                        RayStart = new Vector3(120, 130, 30),
                    }, token);
                    var packet = await peer.ExpectAsync(MessageId.RezObject, token);
                    Assert.Equal(0, packet.Body[106]); // RezSelected
                    Assert.Equal(1, packet.Body[107]); // RemoveItem
                    peer.Ack(110, packet.Sequence);
                    var id = Guid.NewGuid();
                    peer.Send(MessageId.ObjectUpdate, 111, ObjectFull(43, id, new Vector3(120, 130, 25), ObjectFlags.CreateSelected));
                    await peer.ExpectAsync(MessageId.ObjectSelect, token);
                    peer.Send(MessageId.ObjectProperties, 112, ObjectPropertiesBody(id, GridFixture.Agent, "Fixture"));
                    Assert.Equal(id, (await creating).Id);
                    await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                    var confirmation = await ExpectEventAsync<InventoryObjectRezzedEvent>(reader, _ => true);
                    Assert.Equal(s_managementItem, confirmation.ItemId);
                    Assert.True(confirmation.RemovedFromInventory);
                }, peer);
        }

        [Fact]
        public async Task AnItemOfSeveralObjectsGivesThemAll()
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem) ? InventoryRezItem(GridFixture.Agent, "coalesced") : ManagementOrdinaryFolder(request)),
                async (client, token) =>
                {
                    using var changes = client.Subscribe<ObjectChangedEvent>();
                    await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                    var creating = client.Objects.RezInventoryObjectsAsync(s_managementItem, new InventoryObjectPlacement(new Vector3(120, 130, 25)), token);
                    var packet = await peer.ExpectAsync(MessageId.RezObject, token);
                    Assert.Equal(0x200000, packet.Body[108] | packet.Body[109] << 8 | packet.Body[110] << 16 | packet.Body[111] << 24);
                    peer.Ack(110, packet.Sequence);
                    Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
                    var foreign = Guid.NewGuid();
                    peer.Send(MessageId.ObjectUpdate, 111, ObjectFull(43, ids[0], new Vector3(110, 130, 25), ObjectFlags.OwnedByYou));
                    peer.Send(MessageId.ObjectUpdate, 112, ObjectFull(44, foreign, new Vector3(120, 130, 25), ObjectFlags.None));
                    peer.Send(MessageId.ObjectUpdate, 113, ObjectFull(45, ids[1], new Vector3(140, 130, 25), ObjectFlags.OwnedByYou));
                    await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == ids[1]);
                    Assert.False(creating.IsCompleted);
                    while (creating.IsCompleted == false)
                    {
                        token.ThrowIfCancellationRequested();
                        clock.Advance(TimeSpan.FromMilliseconds(100));
                        await Task.Delay(1, token);
                    }

                    Assert.Equal(ids, (await creating).Select(static root => root.Id));
                }, peer, time: clock);
        }

        [Theory]
        [InlineData("success")]
        [InlineData("coalesced")]
        public async Task ARefusedRezNamesTheActiveGroupAndEndsAtOnce(string variant)
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem) ? InventoryRezItem(GridFixture.Agent, variant) : ManagementOrdinaryFolder(request)),
                async (client, token) =>
                {
                    var group = Guid.NewGuid();
                    using var active = client.Subscribe<ActiveGroupEvent>();
                    await using var reader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
                    peer.Send(MessageId.AgentDataUpdate, 109, ActiveGroupBody(group, "Fixture Group", "Member", 0));
                    await ExpectEventAsync<ActiveGroupEvent>(reader, item => item.GroupId == group);

                    var creating = client.Objects.RezInventoryAsync(s_managementItem, new InventoryObjectPlacement(new Vector3(120, 130, 25)), token);
                    var packet = await peer.ExpectAsync(MessageId.RezObject, token);
                    Assert.Equal(group, new Guid(packet.Body.AsSpan(32, 16), bigEndian: true));
                    peer.Ack(110, packet.Sequence);
                    var text = "Can't rez object: failed to calculate rez position."u8;
                    peer.Send(MessageId.AlertMessage, 111, [(byte)(text.Length + 1), .. text, 0, 0, 0]);
                    var error = await Assert.ThrowsAsync<ObjectException>(() => creating.WaitAsync(TimeSpan.FromSeconds(10), token));
                    Assert.Equal("ObjectRezRefused", error.Code);
                }, peer, time: TimeProvider.System);
        }

        private static HttpResponseMessage InventoryRezItem(Guid owner, string variant = "success")
        {
            var baseMask = variant == "metadata" ? "" : "<key>base_mask</key><integer>2147483647</integer>";
            var ownerMask = variant == "no-copy" ? 0 : 2147483647;
            var flags = variant == "coalesced" ? 0x200000 : 0;
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{s_managementItem:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                <key>name</key><string>Fixture</string><key>desc</key><string>Description</string>
                <key>type</key><string>object</string><key>inv_type</key><string>object</string><key>flags</key><integer>{flags}</integer>
                <key>asset_id</key><uuid>{Guid.Empty:D}</uuid><key>created_at</key><integer>123</integer>
                <key>sale_info</key><map><key>sale_type</key><string>not</string><key>sale_price</key><integer>10</integer></map>
                <key>permissions</key><map><key>owner_id</key><uuid>{owner:D}</uuid><key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>group_id</key><uuid>{Guid.Empty:D}</uuid>{baseMask}<key>owner_mask</key><integer>{ownerMask}</integer>
                <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer><key>next_owner_mask</key><integer>57344</integer>
                <key>is_owner_group</key><boolean>false</boolean></map></map></llsd>
                """);
        }
    }
}
