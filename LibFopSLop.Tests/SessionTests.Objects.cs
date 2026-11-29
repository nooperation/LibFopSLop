using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_objectId = new("12345678-1234-5678-1234-123456789abc");

        [Theory]
        [InlineData(PrimitiveKind.Prism)]
        [InlineData(PrimitiveKind.Pyramid)]
        [InlineData(PrimitiveKind.Tetrahedron)]
        [InlineData(PrimitiveKind.CylinderHemi)]
        [InlineData(PrimitiveKind.Cone)]
        [InlineData(PrimitiveKind.ConeHemi)]
        [InlineData(PrimitiveKind.SphereHemi)]
        [InlineData(PrimitiveKind.Tube)]
        [InlineData(PrimitiveKind.Ring)]
        public async Task ObjectCreationSendsTheSelectedCreateToolVolumeKind(PrimitiveKind kind)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(120, 130, 0))
                {
                    Kind = kind,
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(120, 130, 25),
                }, token);
                var add = await grid.Simulator.ExpectAsync(MessageId.ObjectAdd, token);
                Assert.Equal(SimMessages.PrimitiveShapeBytes(ObjectController.PresetShape(kind)), add.Body[54..77]);
                grid.Simulator.Ack(104, add.Sequence);
                var createdId = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(45, createdId, new Vector3(120, 130, 25), ObjectFlags.CreateSelected, kind: kind));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(createdId, GridFixture.Agent, "Object"));
                Assert.Equal(kind, (await create).Kind);
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void GlobalPositionSelectsTheContainingRegionHandle()
        {
            var handle = RegionsClient.HandleFromGlobal(992 * 256 + 100.5, 755 * 256 + 200.25);
            Assert.Equal(((ulong)(992 * 256) << 32) | (755 * 256), handle);
            Assert.Throws<ArgumentOutOfRangeException>(() => RegionsClient.HandleFromGlobal(-1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => RegionsClient.HandleFromGlobal(0, double.NaN));
        }

        [Fact]
        public async Task BatchedIncludeInSearchSendsFlagsThenOnePackedMessageAndConfirmsBoth()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var otherId = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");
                var baseFlags = ObjectFlags.OwnedByYou | ObjectFlags.CanModify;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), baseFlags));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, otherId, new Vector3(121, 130, 25), baseFlags));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == otherId);
                var setting = client.Objects.SetIncludeInSearchAsync([s_objectId, otherId], true, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), baseFlags));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(44, otherId, new Vector3(121, 130, 25), baseFlags));
                var firstFlags = await grid.Simulator.ExpectAsync(MessageId.ObjectFlagUpdate, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(firstFlags.Body.AsSpan(32)));
                grid.Simulator.Ack(106, firstFlags.Sequence);
                var secondFlags = await grid.Simulator.ExpectAsync(MessageId.ObjectFlagUpdate, token);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(secondFlags.Body.AsSpan(32)));
                grid.Simulator.Ack(107, secondFlags.Sequence);
                var include = await grid.Simulator.ExpectAsync(MessageId.ObjectIncludeInSearch, token);
                Assert.Equal((byte)2, include.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(include.Body.AsSpan(33)));
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(include.Body.AsSpan(38)));
                grid.Simulator.Ack(108, include.Sequence);
                var included = baseFlags | ObjectFlags.IncludeInSearch;
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), included));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(44, otherId, new Vector3(121, 130, 25), included));
                var confirmed = await setting;
                Assert.Equal(2, confirmed.Count);
                Assert.All(confirmed, snapshot => Assert.True((snapshot.Flags & ObjectFlags.IncludeInSearch) != 0));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectCreationAndDeletionRequireSimulatorRepliesRatherThanAcks()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(120, 130, 0))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(120, 130, 25),
                }, token);
                var add = await grid.Simulator.ExpectAsync(MessageId.ObjectAdd, token);
                Assert.Equal(144, add.Body.Length);
                Assert.Equal((byte)9, add.Body[48]);
                Assert.Equal((byte)ObjectMaterial.Wood, add.Body[49]);
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(add.Body.AsSpan(50)));
                Assert.Equal((byte)0, add.Body[77]);
                Assert.Equal(25f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(86)));
                Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(98)));
                Assert.Equal(Convert.FromHexString("1001000000006464000000000000000000000000000000"), add.Body[54..77]);
                grid.Simulator.Ack(104, add.Sequence);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.False(create.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(44, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CreateSelected | ObjectFlags.OwnedByYou));
                // This identity was already seen, so it must not become a new creation candidate.
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.LocalId == 44);
                Assert.False(create.IsCompleted);
                var createdId = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(45, createdId, new Vector3(120, 130, 25), ObjectFlags.CreateSelected));
                var select = await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(select.Body.AsSpan(33)));
                Assert.False(create.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectProperties, 108, ObjectPropertiesBody(createdId, GridFixture.Agent, "Object"));
                Assert.Equal(createdId, (await create).Id);
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);

                var delete = client.Objects.DeleteAsync(createdId, force: true, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 109, ObjectPropertiesBody(createdId, GridFixture.Agent, "Object"));
                var deletion = await grid.Simulator.ExpectAsync(MessageId.ObjectDelete, token);
                Assert.Equal((byte)1, deletion.Body[32]);
                Assert.Equal((byte)1, deletion.Body[33]);
                Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(deletion.Body.AsSpan(34)));
                grid.Simulator.Ack(110, deletion.Sequence);
                Assert.False(delete.IsCompleted);
                grid.Simulator.Send(MessageId.KillObject, 111, [1, 45, 0, 0, 0]);
                await delete;
                var removed = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == createdId && update.Change == SceneChange.Removed);
                Assert.Equal(createdId, removed.Object.Id);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(45, createdId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                grid.Simulator.Send(MessageId.StartPingCheck, 112, [1, 0, 0, 0, 0]);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.DoesNotContain(client.Objects.GetObserved(), item => item.Id == createdId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ExplicitSelectionBatchesByRegionPersistsAndDeselects()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var selections = client.Subscribe<ObjectSelectionChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var selectionReader = selections.ReadAllAsync(token).GetAsyncEnumerator(token);
            var activeId = Guid.NewGuid();
            var neighbourId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 122,
                    ObjectFull(60, activeId, new Vector3(10, 20, 25), ObjectFlags.CanModify));
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123,
                    ObjectFull(61, neighbourId, new Vector3(10, 20, 25), ObjectFlags.CanModify, regionHandle: NeighborHandle),
                    PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == activeId);
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == neighbourId);

                var selecting = client.Objects.SelectAsync([activeId, neighbourId], token);
                var activeSelect = await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(1, activeSelect.Body[32]);
                Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(activeSelect.Body.AsSpan(33)));
                var neighbourSelect = await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(1, neighbourSelect.Body[32]);
                Assert.Equal(61u, BinaryPrimitives.ReadUInt32LittleEndian(neighbourSelect.Body.AsSpan(33)));
                grid.Simulator.Send(MessageId.ObjectProperties, 124, ObjectPropertiesBody(activeId, GridFixture.Agent, "Active"));
                grid.Neighbor.Send(MessageId.ObjectProperties, 125,
                    ObjectPropertiesBody(neighbourId, GridFixture.Agent, "Neighbour"), PacketFlags.Reliable);
                var selected = await selecting;
                Assert.Equal(2, selected.Count);
                Assert.Equal("Active", selected[0].Name);
                Assert.Equal("Neighbour", selected[1].Name);
                Assert.Equal(2, client.Objects.SelectedIds.Count);
                Assert.Contains(activeId, client.Objects.SelectedIds);
                Assert.Contains(neighbourId, client.Objects.SelectedIds);
                await ExpectEventAsync<ObjectSelectionChangedEvent>(selectionReader, item => item.SelectedIds.Count == 2);

                // A property read on an explicitly selected object must not deselect it.
                var reading = client.Objects.GetPropertiesAsync(activeId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 126, ObjectPropertiesBody(activeId, GridFixture.Agent, "Active"));
                Assert.Equal("Active", (await reading).Name);
                Assert.Equal(2, client.Objects.SelectedIds.Count);
                Assert.Contains(activeId, client.Objects.SelectedIds);

                var deselecting = client.Objects.DeselectAsync(cancellationToken: token);
                var activeDeselect = await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
                Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(activeDeselect.Body.AsSpan(33)));
                var neighbourDeselect = await grid.Neighbor.ExpectAsync(MessageId.ObjectDeselect, token);
                Assert.Equal(61u, BinaryPrimitives.ReadUInt32LittleEndian(neighbourDeselect.Body.AsSpan(33)));
                await deselecting;
                Assert.Empty(client.Objects.SelectedIds);
                await ExpectEventAsync<ObjectSelectionChangedEvent>(selectionReader, item => item.SelectedIds.Count == 0);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BatchTransformsPackEveryRootInOneRegionMessageAndConfirmEach()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var flags = ObjectFlags.CanModify | ObjectFlags.OwnedByYou;
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(60, first, new Vector3(10, 20, 25), flags));
                grid.Simulator.Send(MessageId.ObjectUpdate, 121, ObjectFull(61, second, new Vector3(30, 40, 25), flags));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == first);
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == second);

                var moving = client.Objects.SetTransformsAsync(new[]
                {
                    new ObjectBatchTransform(first, new ObjectTransform(Position: new Vector3(11, 20, 25))),
                    new ObjectBatchTransform(second, new ObjectTransform(Scale: new Vector3(2)) { ApplyToLinkedSet = false }),
                }, token);

                var packet = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(2, packet.Body[32]);
                Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)));
                Assert.Equal(9, packet.Body[37]);
                Assert.Equal(12, packet.Body[38]);
                Assert.Equal(11f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(39)));
                Assert.Equal(20f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(43)));
                Assert.Equal(25f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(47)));
                Assert.Equal(61u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(51)));
                Assert.Equal(4, packet.Body[55]);
                Assert.Equal(12, packet.Body[56]);
                Assert.Equal(2f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(57)));

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(60, first, new Vector3(11, 20, 25), flags));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 123, ObjectFull(61, second, new Vector3(30, 40, 25), flags, scale: new Vector3(2)));
                var confirmed = await moving;
                Assert.Equal(2, confirmed.Count);
                Assert.Equal(new Vector3(11, 20, 25), confirmed[0].Position);
                Assert.Equal(new Vector3(2), confirmed[1].Scale);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BatchTransformsRouteEachRootToItsOwnRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var activeId = Guid.NewGuid();
            var neighbourId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var flags = ObjectFlags.CanModify | ObjectFlags.OwnedByYou;
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(60, activeId, new Vector3(10, 20, 25), flags));
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123,
                    ObjectFull(61, neighbourId, new Vector3(10, 20, 25), flags, regionHandle: NeighborHandle),
                    PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == activeId);
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == neighbourId);

                var moving = client.Objects.SetTransformsAsync(new[]
                {
                    new ObjectBatchTransform(activeId, new ObjectTransform(Position: new Vector3(12, 20, 25))),
                    new ObjectBatchTransform(neighbourId, new ObjectTransform(Position: new Vector3(13, 20, 25))),
                }, token);
                var activePacket = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(1, activePacket.Body[32]);
                Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(activePacket.Body.AsSpan(33)));
                var neighbourPacket = await grid.Neighbor.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(1, neighbourPacket.Body[32]);
                Assert.Equal(61u, BinaryPrimitives.ReadUInt32LittleEndian(neighbourPacket.Body.AsSpan(33)));

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 124, ObjectFull(60, activeId, new Vector3(12, 20, 25), flags));
                await grid.Neighbor.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Neighbor.Send(MessageId.ObjectUpdate, 125,
                    ObjectFull(61, neighbourId, new Vector3(13, 20, 25), flags, regionHandle: NeighborHandle),
                    PacketFlags.Reliable);
                Assert.Equal(2, (await moving).Count);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectCreationCanTargetANeighbourRegionAndARayTarget()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var rayTarget = Guid.NewGuid();
            var activeDecoy = Guid.NewGuid();
            var createdId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(10, 20, 25))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(10, 20, 60),
                    RegionHandle = NeighborHandle,
                    RayTargetId = rayTarget,
                }, token);
                var add = await grid.Neighbor.ExpectAsync(MessageId.ObjectAdd, token);
                var targetBytes = rayTarget.ToByteArray(bigEndian: true);
                Assert.True(add.Body.AsSpan().IndexOf(targetBytes) >= 0);
                Assert.Equal(60f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(86)));
                Assert.Equal(25f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(98)));

                // A same-position CreateSelected object on the active circuit must not satisfy the neighbour create.
                grid.Simulator.Send(MessageId.ObjectUpdate, 122,
                    ObjectFull(50, activeDecoy, new Vector3(10, 20, 25), ObjectFlags.CreateSelected));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == activeDecoy);
                Assert.False(create.IsCompleted);

                grid.Neighbor.Send(MessageId.ObjectUpdate, 123,
                    ObjectFull(51, createdId, new Vector3(10, 20, 25), ObjectFlags.CreateSelected, regionHandle: NeighborHandle),
                    PacketFlags.Reliable);
                var select = await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(51u, BinaryPrimitives.ReadUInt32LittleEndian(select.Body.AsSpan(33)));
                Assert.False(create.IsCompleted);
                grid.Neighbor.Send(MessageId.ObjectProperties, 124, ObjectPropertiesBody(createdId, GridFixture.Agent, "Neighbor cube"),
                    PacketFlags.Reliable);
                Assert.Equal(createdId, (await create).Id);
                await grid.Neighbor.ExpectAsync(MessageId.ObjectDeselect, token);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectEditsRejectOtherOwnersAndWaitForMatchingMetadataReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var rejected = client.Objects.SetNameAsync(s_objectId, "Renamed", token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, Guid.NewGuid(), "Object"));
                Assert.Equal("ObjectNotOwned", (await Assert.ThrowsAsync<ObjectException>(() => rejected)).Code);
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);

                var rename = client.Objects.SetNameAsync(s_objectId, "Renamed", token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                var write = await grid.Simulator.ExpectAsync(MessageId.ObjectName, token);
                Assert.Equal("Renamed\0", Encoding.UTF8.GetString(write.Body.AsSpan(38)));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
                Assert.False(rename.IsCompleted);
                while (grid.Clock.TimerCount < 3)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 108, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Renamed"));
                Assert.Equal("Renamed", (await rename).Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectCreationTimeoutNeverResendsTheMutationOrReportsSuccess()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<ObjectOperationUnconfirmedEvent>();
            await using var reader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(120, 130, 25)), token);
                var add = await grid.Simulator.ExpectAsync(MessageId.ObjectAdd, token);
                grid.Simulator.Ack(104, add.Sequence);
                while (grid.Clock.TimerCount < 2)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromSeconds(21));
                Assert.Equal("ObjectCreationTimeout", (await Assert.ThrowsAsync<ObjectException>(() => create)).Code);
                Assert.Equal("ObjectCreationTimeout", (await ExpectEventAsync<ObjectOperationUnconfirmedEvent>(reader, update => update.Operation == "Create")).Code);
                Assert.Empty(client.Objects.GetObserved());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LocalIdReuseCannotBeMistakenForConfirmedObjectDeletion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var delete = client.Objects.DeleteAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDelete, token);
                var replacement = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, replacement, new Vector3(120, 130, 25), ObjectFlags.None));
                Assert.Equal("ObjectIdentityReplaced", (await Assert.ThrowsAsync<ObjectException>(() => delete)).Code);
                var observed = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == replacement);
                Assert.Equal(SceneChange.Added, observed.Change);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void ObjectPropertiesRejectMalformedPagesWithoutPublishingPartialRows()
        {
            var first = ObjectPropertiesBody(s_objectId, GridFixture.Agent, "First", textureId: GridFixture.Session);
            var secondId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var second = ObjectPropertiesBody(secondId, GridFixture.Agent, "Second");
            byte[] complete = [2, .. first[1..], .. second[1..]];
            Assert.True(SimMessages.TryReadObjectProperties(complete, out var properties));
            Assert.Equal([s_objectId, secondId], properties.Select(item => item.Id));
            Assert.Equal([GridFixture.Session], properties[0].TextureIds);
            Assert.False(SimMessages.TryReadObjectProperties(complete[..^1], out var partial));
            Assert.Empty(partial);
            Assert.False(SimMessages.TryReadObjectProperties([.. complete, 0], out var trailing));
            Assert.Empty(trailing);
        }

        [Fact]
        public async Task ObjectUpdateExposesHoverTextAndColourAndClearsWhenRemoved()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120,
                    ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou,
                        text: "LibFopSLop hover", textColor: [0x11, 0x22, 0x33, 0xFF]));
                var first = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.Equal("LibFopSLop hover", first.Object.Text);
                Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0xFF }, first.Object.TextColor);

                // An update always carries the object's current text, so an empty field clears the hover text.
                grid.Simulator.Send(MessageId.ObjectUpdate, 121,
                    ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou, textColor: [0x11, 0x22, 0x33, 0xFF]));
                var cleared = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Text is null && update.Object.Id == s_objectId);
                Assert.Null(cleared.Object.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task CompressedObjectUpdateParsesHoverTextOnlyWhenFlagIsSet()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120,
                    ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou,
                        text: "LibFopSLop hover", textColor: [0x11, 0x22, 0x33, 0xFF]));
                var first = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.Equal("LibFopSLop hover", first.Object.Text);

                // FLAGS_TEXT is not set, so the compressed payload carries no text and the last known value stays.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 121,
                    CompressedObject(60, 0, s_objectId, 0x20, x: 125f));
                var moved = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    update => update.Object.Id == s_objectId && update.Object.Position?.X is 125f);
                Assert.Equal("LibFopSLop hover", moved.Object.Text);
                Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0xFF }, moved.Object.TextColor);

                // With FLAGS_TEXT the compressed payload replaces both the text and its colour.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 122,
                    CompressedObject(60, 0, s_objectId, 0x20 | 0x04, x: 126f,
                        text: "compressed hover", textColor: [0x44, 0x55, 0x66, 0xFF]));
                var replaced = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    update => update.Object.Id == s_objectId && update.Object.Position?.X is 126f);
                Assert.Equal("compressed hover", replaced.Object.Text);
                Assert.Equal(new byte[] { 0x44, 0x55, 0x66, 0xFF }, replaced.Object.TextColor);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CompressedUpdateParsesTextureEntryExtraParamsShapeAndOmega()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var texture = Guid.Parse("eeee3333-4444-5555-6666-777777777777");
                var faces = SimTextureEntries.Encode([new SimTextureFace(texture, 255, 255, 255, 255, 1, 1, 0, 0, 0, 0, 0, 0, Guid.Empty)]);
                var fullShape = ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None)[120..143];
                byte[] packedShape = [fullShape[0], .. fullShape[2..17], fullShape[1], .. fullShape[17..]];
                Assert.True(SimMessages.TryReadPrimitiveShape(packedShape, packed: true, out var probedShape));
                Assert.Equal((byte)0x10, probedShape!.PathCurve);
                Assert.Equal((byte)1, probedShape.ProfileCurve);
                var light = SimMessages.EncodeLight(new SimLightParams(255, 128, 0, 200, 20, 10, 0.75f));
                var extra = new byte[1 + sizeof(ushort) + sizeof(uint) + light.Length];
                extra[0] = 1;
                BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(1), (ushort)SimExtraParamType.Light);
                BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(3), (uint)light.Length);
                light.CopyTo(extra, 7);

                var compressedBody = CompressedObjectWithDetails(60, s_objectId, 0x20, 7, extra, packedShape, faces,
                    omega: new Vector3(0, 0, 1.5f));
                var compressedData = compressedBody[17..];
                Assert.Equal(0xA0u, BinaryPrimitives.ReadUInt32LittleEndian(compressedData.AsSpan(64)));
                Assert.Equal((byte)0x10, compressedData[100 + extra.Length]);
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 120, compressedBody);
                var update = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                Assert.Equal((byte)7, update.Object.AttachmentState);
                Assert.NotNull(update.Object.Shape);
                Assert.Equal((byte)0x10, update.Object.Shape.PathCurve);
                Assert.Equal((byte)1, update.Object.Shape.ProfileCurve);
                Assert.NotNull(update.Object.ExtraParams?.Light);
                Assert.Equal(20f, update.Object.ExtraParams.Light.Radius, 0.001f);
                Assert.Equal(faces, update.Object.TextureEntry);
                Assert.NotNull(update.Object.AngularVelocity);
                Assert.Equal(1.5f, update.Object.AngularVelocity.Value.Z, 0.001f);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CompressedNonPrimitivePcodesReachTheSceneTracker()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            using var objects = client.Subscribe<WorldObjectChangedEvent>();
            await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var avatarId = Guid.Parse("aaaa3333-4444-5555-6666-777777777777");
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 120,
                    CompressedNonPrimitive(70, avatarId, pcode: 47, new Vector3(11, 12, 13)));
                var avatar = await ExpectEventAsync<AvatarChangedEvent>(avatarReader, item => item.Entity.Id == avatarId);
                Assert.Equal(70u, avatar.Entity.LocalId);
                Assert.Equal(new Vector3(11, 12, 13), avatar.Entity.Position);

                var treeId = Guid.Parse("aaaa4444-5555-6666-7777-888888888888");
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 121,
                    CompressedNonPrimitive(71, treeId, pcode: 1, new Vector3(21, 22, 23)));
                var tree = await ExpectEventAsync<WorldObjectChangedEvent>(objectReader, item => item.Entity.Id == treeId);
                Assert.Equal(new Vector3(21, 22, 23), tree.Entity.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CompressedNonPrimitive(byte localId, Guid id, byte pcode, Vector3 position,
            ulong regionHandle = GridFixture.RegionHandle)
        {
            const int DataLength = 88;
            var data = new byte[DataLength];
            id.TryWriteBytes(data, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), localId);
            data[20] = pcode;
            data[21] = 3;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(28), 1f);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(40), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(44), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(48), position.Z);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(64), 0x20);
            var body = new byte[17 + DataLength];
            BinaryPrimitives.WriteUInt64LittleEndian(body, regionHandle);
            body[10] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), 0x20);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), DataLength);
            data.CopyTo(body, 17);
            return body;
        }

        private static byte[] CompressedObjectWithDetails(byte localId, Guid id, uint flags, byte state, byte[] extraParams,
            byte[] volumeParams, byte[] textureEntry, Vector3? omega = null)
        {
            var hasOmega = omega is not null;
            var prefix = hasOmega ? 100 : 88;
            var tail = new byte[extraParams.Length + volumeParams.Length + sizeof(uint) + textureEntry.Length];
            extraParams.CopyTo(tail, 0);
            volumeParams.CopyTo(tail, extraParams.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(extraParams.Length + volumeParams.Length), (uint)textureEntry.Length);
            textureEntry.CopyTo(tail, extraParams.Length + volumeParams.Length + sizeof(uint));
            var data = new byte[prefix + tail.Length];
            id.TryWriteBytes(data, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), localId);
            data[20] = 9;
            data[21] = state;
            data[26] = (byte)ObjectMaterial.Wood;
            data[27] = (byte)ObjectClickAction.Touch;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(40), 125f);
            flags |= 0x20;
            if (hasOmega == true)
            {
                flags |= 0x80;
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(84), omega!.Value.X);
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(88), omega.Value.Y);
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(92), omega.Value.Z);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(64), flags);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(hasOmega ? 96 : 84), 0);
            tail.CopyTo(data, prefix);
            var dataLength = data.Length;
            var body = new byte[17 + dataLength];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), checked((ushort)dataLength));
            data.CopyTo(body, 17);
            return body;
        }

        private static byte[] CompressedObject(byte localId, uint parent, Guid id, uint flags, float x = 0f,
            string? text = null, byte[]? textColor = null)
        {
            var textBytes = text is null ? [] : System.Text.Encoding.UTF8.GetBytes(text);
            var carriesText = (flags & 0x04) != 0;
            var textPayload = carriesText ? textBytes.Length + 1 + 4 : 0;
            var body = new byte[17 + 88 + textPayload];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), (ushort)(88 + textPayload));
            var entry = body.AsSpan(17);
            id.TryWriteBytes(entry, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[16..], localId);
            entry[20] = 9;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[64..], flags);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[84..], parent);
            BinaryPrimitives.WriteSingleLittleEndian(entry[40..], x);
            if (carriesText)
            {
                var tail = entry[88..];
                textBytes.CopyTo(tail);
                tail[textBytes.Length] = 0;
                (textColor ?? [0, 0, 0, 0xFF]).CopyTo(tail[(textBytes.Length + 1)..]);
            }

            return body;
        }
        private static byte[] ObjectFull(byte localId, Guid id, Vector3 position, ObjectFlags flags, Vector3? scale = null, Quaternion? rotation = null,
            ObjectMaterial material = ObjectMaterial.Wood, PrimitiveKind kind = PrimitiveKind.Cube, uint parentLocalId = 0, ObjectClickAction clickAction = ObjectClickAction.Touch,
            byte[]? textureEntry = null, string? mediaUrl = null, byte[]? shapeBytes = null, byte[]? extraParams = null,
            string? text = null, byte[]? textColor = null, ulong regionHandle = GridFixture.RegionHandle,
            Vector3? velocity = null, Vector3? acceleration = null, Vector3? angularVelocity = null,
            byte state = 0, string? nameValues = null, uint crc = 0)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            var fixedBody = new byte[224];
            BinaryPrimitives.WriteUInt64LittleEndian(fixedBody, regionHandle);
            fixedBody[10] = 1;
            fixedBody[11] = localId;
            fixedBody[15] = state;
            id.TryWriteBytes(fixedBody.AsSpan(16), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(fixedBody.AsSpan(32), crc);
            fixedBody[36] = 9;
            fixedBody[37] = (byte)material;
            fixedBody[38] = (byte)clickAction;
            var dimensions = scale ?? new Vector3(0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(39), dimensions.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(43), dimensions.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(47), dimensions.Z);
            fixedBody[51] = 60;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(52), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(56), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(60), position.Z);
            var linearVelocity = velocity ?? Vector3.Zero;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(64), linearVelocity.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(68), linearVelocity.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(72), linearVelocity.Z);
            var linearAcceleration = acceleration ?? Vector3.Zero;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(76), linearAcceleration.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(80), linearAcceleration.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(84), linearAcceleration.Z);
            var orientation = rotation ?? Quaternion.Identity;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(88), orientation.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(92), orientation.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(96), orientation.Z);
            var omega = angularVelocity ?? Vector3.Zero;
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(100), omega.X);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(104), omega.Y);
            BinaryPrimitives.WriteSingleLittleEndian(fixedBody.AsSpan(108), omega.Z);
            BinaryPrimitives.WriteUInt32LittleEndian(fixedBody.AsSpan(116), (uint)flags);
            BinaryPrimitives.WriteUInt32LittleEndian(fixedBody.AsSpan(112), parentLocalId);
            var shape = SimMessages.PrimitiveShapeBytes(ObjectController.PresetShape(kind));
            if (shapeBytes is { Length: 23 } supplied)
            {
                shape = supplied;
            }

            shape.CopyTo(fixedBody, 120);
            writer.Write(fixedBody.AsSpan(0, 143));
            var faces = textureEntry ?? [];
            writer.Write(checked((ushort)faces.Length));
            writer.Write(faces);
            writer.Write((byte)0); // TextureAnim
            if (nameValues is null)
            {
                writer.Write((ushort)0); // NameValue
            }
            else
            {
                var nameValueBytes = Encoding.UTF8.GetBytes(nameValues + "\0");
                writer.Write((ushort)nameValueBytes.Length);
                writer.Write(nameValueBytes);
            }
            writer.Write((ushort)0); // Data
            WriteVariableString(writer, text ?? ""); // Text
            writer.Write(textColor ?? new byte[4]); // TextColor
            WriteVariableString(writer, mediaUrl ?? "");
            writer.Write((byte)0); // PSBlock
            if (extraParams is null)
            {
                writer.Write((byte)0); // ExtraParams
            }
            else
            {
                writer.Write((byte)extraParams.Length); // ExtraParams Variable 1
                writer.Write(extraParams);
            }
            writer.Write(new byte[66]); // Sound, owner, gain, flags, radius, joint data
            return stream.ToArray();
        }

        private static void WriteVariableString(BinaryWriter writer, string value)
        {
            if (value.Length == 0)
            {
                writer.Write((byte)0);
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(value + "\0");
            writer.Write(checked((byte)bytes.Length));
            writer.Write(bytes);
        }

        private static byte[] ObjectPropertiesBody(Guid id, Guid owner, string name, Guid? textureId = null, uint nextOwnerMask = uint.MaxValue, uint ownerMask = uint.MaxValue,
            byte saleType = 0, int salePrice = 0, Guid[]? textureIds = null, Guid? group = null, uint category = 0)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write((byte)1);
            writer.Write(id.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write((group ?? Guid.Empty).ToByteArray(bigEndian: true));
            writer.Write(0UL);
            for (var mask = 0; mask < 5; mask++)
            {
                var value = mask switch
                {
                    1 => ownerMask,
                    4 => nextOwnerMask,
                    _ => uint.MaxValue,
                };
                writer.Write(value);
            }

            writer.Write(0);
            writer.Write(saleType);
            writer.Write(salePrice);
            writer.Write(new byte[3]);
            writer.Write(category);
            writer.Write((short)1);
            writer.Write(new byte[64]);
            foreach (var text in new[] { name, "", "", "" })
            {
                var bytes = Encoding.UTF8.GetBytes(text + "\0");
                writer.Write(checked((byte)bytes.Length));
                writer.Write(bytes);
            }

            if (textureIds is { Length: > 0 } faces)
            {
                writer.Write(checked((byte)(faces.Length * 16)));
                foreach (var face in faces)
                {
                    writer.Write(face.ToByteArray(bigEndian: true));
                }
            }
            else if (textureId is { } texture)
            {
                writer.Write((byte)16);
                writer.Write(texture.ToByteArray(bigEndian: true));
            }
            else
            {
                writer.Write((byte)0);
            }

            return stream.ToArray();
        }
    }
}
