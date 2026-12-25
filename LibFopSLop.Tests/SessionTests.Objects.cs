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
        public async Task ObjectCreationDefaultsToTheActiveGroupAndTheViewerRotationPreset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var active = client.Subscribe<ActiveGroupEvent>();
            var group = Guid.Parse("aaaa0000-0000-0000-0000-000000000020");
            try
            {
                await grid.ConnectAsync(client, token);
                await using var activeReader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.AgentDataUpdate, 104, ActiveGroupBody(group, "Fixture Group", "Member", 0));
                await ExpectEventAsync<ActiveGroupEvent>(activeReader, item => item.GroupId == group);

                var create = client.Objects.CreateAsync(new ObjectCreation(new Vector3(120, 130, 0))
                {
                    Kind = PrimitiveKind.Sphere,
                    Placement = ObjectPlacement.Raycast,
                    RayStart = new Vector3(120, 130, 25),
                }, token);
                var add = await grid.Simulator.ExpectAsync(MessageId.ObjectAdd, token);
                Assert.Equal(group, new Guid(add.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(9, add.Body[48]);
                // Sphere/torus/tube/ring presets use setQuat(90 degrees, Y).
                Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(131)), 5);
                Assert.Equal(MathF.Sqrt(0.5f), BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(135)), 5);
                Assert.Equal(0f, BinaryPrimitives.ReadSingleLittleEndian(add.Body.AsSpan(139)), 5);

                grid.Simulator.Ack(105, add.Sequence);
                var createdId = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefac");
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(45, createdId, new Vector3(120, 130, 25), ObjectFlags.CreateSelected, kind: PrimitiveKind.Sphere));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(createdId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectDeselect, token);
                await create;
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(60, activeId, new Vector3(10, 20, 25), ObjectFlags.CanModify));
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123, ObjectFull(61, neighbourId, new Vector3(10, 20, 25), ObjectFlags.CanModify, regionHandle: NeighborHandle), PacketFlags.Reliable);
                // The two circuits are processed independently, so either update may surface first.
                await ExpectObjectChangesAsync(reader, activeId, neighbourId);

                var selecting = client.Objects.SelectAsync([activeId, neighbourId], token);
                var activeSelect = await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(1, activeSelect.Body[32]);
                Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(activeSelect.Body.AsSpan(33)));
                var neighbourSelect = await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(1, neighbourSelect.Body[32]);
                Assert.Equal(61u, BinaryPrimitives.ReadUInt32LittleEndian(neighbourSelect.Body.AsSpan(33)));
                grid.Simulator.Send(MessageId.ObjectProperties, 124, ObjectPropertiesBody(activeId, GridFixture.Agent, "Active"));
                grid.Neighbor.Send(MessageId.ObjectProperties, 125, ObjectPropertiesBody(neighbourId, GridFixture.Agent, "Neighbour"), PacketFlags.Reliable);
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

                // Two reads of one object at once: the second asks when the first has its answer.
                var firstRead = client.Objects.GetPropertiesAsync(activeId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var secondRead = client.Objects.GetPropertiesAsync(activeId, token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ObjectSelect, TimeSpan.FromMilliseconds(100), token));
                grid.Simulator.Send(MessageId.ObjectProperties, 127, ObjectPropertiesBody(activeId, GridFixture.Agent, "Before"));
                Assert.Equal("Before", (await firstRead).Name);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 128, ObjectPropertiesBody(activeId, GridFixture.Agent, "After"));
                Assert.Equal("After", (await secondRead).Name);

                // Names for a list: selected and deselected at once, but not what the user has selected.
                Assert.Equal(0, await client.Objects.RequestPropertiesAsync([activeId, neighbourId], token));
                var listedId = Guid.NewGuid();
                grid.Simulator.Send(MessageId.ObjectUpdate, 129, ObjectFull(62, listedId, new Vector3(10, 20, 25), ObjectFlags.CanModify));
                await ExpectObjectChangesAsync(reader, listedId);
                Assert.Equal(1, await client.Objects.RequestPropertiesAsync([activeId, listedId], token));
                foreach (var message in new[] { MessageId.ObjectSelect, MessageId.ObjectDeselect })
                {
                    var request = await grid.Simulator.ExpectAsync(message, token);
                    Assert.Equal(1, request.Body[32]);
                    Assert.Equal(62u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(33)));
                }

                grid.Simulator.Send(MessageId.ObjectProperties, 130, ObjectPropertiesBody(listedId, GridFixture.Agent, "Listed"));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == listedId && update.Object.Properties?.Name == "Listed");
                Assert.DoesNotContain(listedId, client.Objects.SelectedIds);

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
                var flags = ObjectFlags.CanModify | ObjectFlags.CanMove | ObjectFlags.OwnedByYou;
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
        public async Task BatchTransformsEditWornAttachmentRootsInAttachmentSpace()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var attachmentId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var flags = ObjectFlags.CanModify | ObjectFlags.CanMove | ObjectFlags.OwnedByYou;
                // The agent's own avatar (pcode 47) sets the avatar local id the worn-root test uses.
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, SeatedAvatarBody(GridFixture.Agent, 0, new Vector3(128, 128, 25), localId: 99));
                grid.Simulator.Send(MessageId.ObjectUpdate, 121, ObjectFull(62, attachmentId, new Vector3(0.1f, -0.2f, 0.3f), flags, parentLocalId: 99, state: 1));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == attachmentId);

                // Offsets beyond MAX_ATTACHMENT_DIST are refused before anything is sent.
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.SetTransformsAsync(new[]
                {
                    new ObjectBatchTransform(attachmentId, new ObjectTransform(Position: new Vector3(4f, 0f, 0f))),
                }, token));

                // A negative attachment-local position is valid and sent as is.
                var moving = client.Objects.SetTransformsAsync(new[]
                {
                    new ObjectBatchTransform(attachmentId, new ObjectTransform(Position: new Vector3(0.1f, -0.5f, 0.3f))),
                }, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.MultipleObjectUpdate, token);
                Assert.Equal(1, packet.Body[32]);
                Assert.Equal(62u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(33)));
                Assert.Equal(-0.5f, BinaryPrimitives.ReadSingleLittleEndian(packet.Body.AsSpan(43)));

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(62, attachmentId, new Vector3(0.1f, -0.5f, 0.3f), flags, parentLocalId: 99, state: 1));
                var confirmed = await moving;
                Assert.Equal(new Vector3(0.1f, -0.5f, 0.3f), confirmed[0].Position);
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

                var flags = ObjectFlags.CanModify | ObjectFlags.CanMove | ObjectFlags.OwnedByYou;
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(60, activeId, new Vector3(10, 20, 25), flags));
                grid.Neighbor.Send(MessageId.ObjectUpdate, 123, ObjectFull(61, neighbourId, new Vector3(10, 20, 25), flags, regionHandle: NeighborHandle), PacketFlags.Reliable);
                // The two circuits are processed independently, so either update may surface first.
                await ExpectObjectChangesAsync(reader, activeId, neighbourId);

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
                grid.Neighbor.Send(MessageId.ObjectUpdate, 125, ObjectFull(61, neighbourId, new Vector3(13, 20, 25), flags, regionHandle: NeighborHandle), PacketFlags.Reliable);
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
                grid.Simulator.Send(MessageId.ObjectUpdate, 122, ObjectFull(50, activeDecoy, new Vector3(10, 20, 25), ObjectFlags.CreateSelected));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == activeDecoy);
                Assert.False(create.IsCompleted);

                grid.Neighbor.Send(MessageId.ObjectUpdate, 123, ObjectFull(51, createdId, new Vector3(10, 20, 25), ObjectFlags.CreateSelected, regionHandle: NeighborHandle), PacketFlags.Reliable);
                var select = await grid.Neighbor.ExpectAsync(MessageId.ObjectSelect, token);
                Assert.Equal(51u, BinaryPrimitives.ReadUInt32LittleEndian(select.Body.AsSpan(33)));
                Assert.False(create.IsCompleted);
                grid.Neighbor.Send(MessageId.ObjectProperties, 124, ObjectPropertiesBody(createdId, GridFixture.Agent, "Neighbor cube"), PacketFlags.Reliable);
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
                // Fire the metadata re-read timer once it is registered; counting timers can advance
                // before the 200 ms one exists, leaving it due relative to the new time.
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)), token);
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
                // The god-only force path still uses ObjectDelete; the ordinary Delete key derezzes to Trash.
                var delete = client.Objects.DeleteAsync(s_objectId, force: true, token);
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
                    ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou, text: "LibFopSLop hover", textColor: [0x11, 0x22, 0x33, 0x00]));
                var first = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.Equal("LibFopSLop hover", first.Object.Text);
                Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0xFF }, first.Object.TextColor);

                // An update always carries the object's current text, so an empty field clears the hover text.
                grid.Simulator.Send(MessageId.ObjectUpdate, 121, ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou, textColor: [0x11, 0x22, 0x33, 0x00]));
                var cleared = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Text is null && update.Object.Id == s_objectId);
                Assert.Null(cleared.Object.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task ObjectUpdateDecodesParticleSourceAndClearsWhenAbsent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var textureId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120,
                    ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou,
                        particleSystem: ParticleLegacyBlock(textureId)));
                var first = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.ParticleSystem is not null);
                var particle = Assert.IsType<SimParticleSystem>(first.Object.ParticleSystem);
                Assert.Equal(0x12345678u, particle.Crc);
                Assert.Equal(1, particle.Pattern);
                Assert.Equal(textureId, particle.TextureId);
                Assert.Equal(1f, particle.Particle.MaxAge);
                Assert.Equal(Vector4.One, particle.Particle.StartColor);

                grid.Simulator.Send(MessageId.ObjectUpdate, 121,
                    ObjectFull(60, s_objectId, new Vector3(120, 130, 30), ObjectFlags.OwnedByYou));
                var cleared = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    update => update.Object.Id == s_objectId && update.Object.ParticleSystem is null);
                Assert.Null(cleared.Object.ParticleSystem);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParticleLegacyBlock(Guid textureId)
        {
            var block = new byte[86];
            BinaryPrimitives.WriteUInt32LittleEndian(block, 0x12345678u);
            block[8] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(9), 256);
            textureId.TryWriteBytes(block.AsSpan(36), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(72), 256);
            block[74] = 255;
            block[75] = 255;
            block[76] = 255;
            block[77] = 255;
            block[78] = 255;
            block[79] = 255;
            block[80] = 255;
            block[81] = 255;
            block[82] = 32;
            block[83] = 32;
            block[84] = 32;
            block[85] = 32;
            return block;
        }

        [Fact]
        public async Task ObjectUpdateCarriesAttachedSoundGenericDataAndEveryPcode()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var soundId = Guid.NewGuid();
            var soundOwner = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120,
                    ObjectFull(61, s_objectId, new Vector3(120, 130, 30), ObjectFlags.None,
                        genericData: [3], soundId: soundId, soundOwnerId: soundOwner, soundGain: 0.5f,
                        soundFlags: 1, soundRadius: 20f));
                var first = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.Equal((byte)9, first.Object.Pcode);
                Assert.Equal([3], first.Object.GenericData.ToArray());
                Assert.Equal(3, first.Object.LinksetPrimCount);
                Assert.Equal(
                    (soundId, soundOwner, 0.5f, (byte)1, 20f),
                    (first.Object.AttachedSoundId, first.Object.AttachedSoundOwnerId, first.Object.AttachedSoundGain, first.Object.AttachedSoundFlags, first.Object.AttachedSoundRadius));

                // Trees keep their genome data and do not report a linkset prim count.
                grid.Simulator.Send(MessageId.ObjectUpdate, 121,
                    ObjectFull(62, s_objectId, new Vector3(120, 130, 30), ObjectFlags.None,
                        pcode: 255, genericData: [7, 8], soundId: soundId, soundOwnerId: soundOwner,
                        soundGain: 0.5f, soundFlags: 1, soundRadius: 20f));
                var tree = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Pcode == 255);
                Assert.Equal([7, 8], tree.Object.GenericData.ToArray());
                Assert.Null(tree.Object.LinksetPrimCount);

                // A compressed update without the sound flag keeps the previous loop; with 0x10 it replaces it.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 122, CompressedObject(62, 0, s_objectId, 0x20, x: 121f));
                var kept = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Position?.X is 121f);
                Assert.Equal(soundId, kept.Object.AttachedSoundId);

                var nextSound = Guid.NewGuid();
                grid.Simulator.Send(
                    MessageId.ObjectUpdateCompressed,
                    123,
                    CompressedObject(62, 0, s_objectId, 0x20 | 0x10, x: 122f, soundId: nextSound, soundGain: 0.25f, soundFlags: 3, soundRadius: 5f));
                var replaced = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Position?.X is 122f);
                Assert.Equal(
                    (nextSound, 0.25f, (byte)3, 5f),
                    (replaced.Object.AttachedSoundId, replaced.Object.AttachedSoundGain, replaced.Object.AttachedSoundFlags, replaced.Object.AttachedSoundRadius));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CompressedObjectUpdateClearsHoverTextAndMediaWhenFlagsAreMissing()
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
                        text: "LibFopSLop hover", textColor: [0x11, 0x22, 0x33, 0x00], mediaUrl: "https://example.invalid/media"));
                var first = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                Assert.Equal("LibFopSLop hover", first.Object.Text);
                Assert.Equal("https://example.invalid/media", first.Object.MediaUrl);

                // FLAGS_TEXT is not set, so the compressed update clears the text exactly as the viewer does.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 121, CompressedObject(60, 0, s_objectId, 0x20, x: 125f));
                var moved = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId && update.Object.Position?.X is 125f);
                Assert.Null(moved.Object.Text);
                Assert.Null(moved.Object.TextColor);
                Assert.Null(moved.Object.MediaUrl);

                // With FLAGS_TEXT and the media flag the compressed payload replaces both; a later packet without
                // either flag clears them again.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 122,
                    CompressedObject(60, 0, s_objectId, 0x20 | 0x04 | 0x200, x: 126f, text: "compressed hover", textColor: [0x44, 0x55, 0x66, 0x00], mediaUrl: "https://example.invalid/next"));
                var replaced = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId && update.Object.Position?.X is 126f);
                Assert.Equal("compressed hover", replaced.Object.Text);
                Assert.Equal(new byte[] { 0x44, 0x55, 0x66, 0xFF }, replaced.Object.TextColor);
                Assert.Equal("https://example.invalid/next", replaced.Object.MediaUrl);

                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 123, CompressedObject(60, 0, s_objectId, 0x20, x: 127f));
                var cleared = await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId && update.Object.Position?.X is 127f);
                Assert.Null(cleared.Object.Text);
                Assert.Null(cleared.Object.MediaUrl);
                Assert.Null(cleared.Object.TextColor);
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

                var compressedBody = CompressedObjectWithDetails(60, s_objectId, 0x20, 7, extra, packedShape, faces, omega: new Vector3(0, 0, 1.5f));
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
        public async Task FullUpdateCarriesTextureAnimationAndCompressedVolumeUpdatesReplaceIt()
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
                var animation = new byte[16];
                animation[0] = 0x03; // ON | LOOP
                animation[1] = 0xFF; // all faces
                animation[2] = 4;
                animation[3] = 4;
                BinaryPrimitives.WriteSingleLittleEndian(animation.AsSpan(4), 0f);
                BinaryPrimitives.WriteSingleLittleEndian(animation.AsSpan(8), 16f);
                BinaryPrimitives.WriteSingleLittleEndian(animation.AsSpan(12), 2f);

                grid.Simulator.Send(
                    MessageId.ObjectUpdate,
                    120,
                    ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None, textureAnimation: animation));
                var update = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                Assert.Equal(animation, update.Object.TextureAnimation);

                // A compressed volume update without flag 0x40 clears the animation (llvovolume.cpp deletes
                // mTextureAnimp), exactly as an empty full-update TextureAnim does.
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 121, CompressedObject(60, 0, s_objectId, 0x20, x: 2f));
                var compressed = await ExpectEventAsync<ObjectChangedEvent>(
                    reader,
                    item => item.Object.Id == s_objectId && item.Change == SceneChange.Updated);
                Assert.Null(compressed.Object.TextureAnimation);

                // With 0x40 the block follows the texture entry as an S32-length binary block.
                var fullShape = ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None)[120..143];
                byte[] packedShape = [fullShape[0], .. fullShape[2..17], fullShape[1], .. fullShape[17..]];
                var faces = SimTextureEntries.Encode([new SimTextureFace(Guid.NewGuid(), 255, 255, 255, 255, 1, 1, 0, 0, 0, 0, 0, 0, Guid.Empty)]);
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 122,
                    CompressedObjectWithDetails(60, s_objectId, 0x20, 0, [0], packedShape, faces, textureAnimation: animation));
                var animated = await ExpectEventAsync<ObjectChangedEvent>(
                    reader,
                    item => item.Object.Id == s_objectId && item.Object.TextureAnimation is not null);
                Assert.Equal(animation, animated.Object.TextureAnimation);
                Assert.Equal(faces, animated.Object.TextureEntry);

                // A full update with an empty TextureAnim clears it.
                grid.Simulator.Send(MessageId.ObjectUpdate, 123, ObjectFull(60, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None));
                var cleared = await ExpectEventAsync<ObjectChangedEvent>(
                    reader,
                    item => item.Object.Id == s_objectId && item.Object.TextureAnimation is null);
                Assert.Null(cleared.Object.TextureAnimation);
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
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 120, CompressedNonPrimitive(70, avatarId, pcode: 47, new Vector3(11, 12, 13)));
                var avatar = await ExpectEventAsync<AvatarChangedEvent>(avatarReader, item => item.Entity.Id == avatarId);
                Assert.Equal(70u, avatar.Entity.LocalId);
                Assert.Equal(new Vector3(11, 12, 13), avatar.Entity.Position);

                var treeId = Guid.Parse("aaaa4444-5555-6666-7777-888888888888");
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 121, CompressedNonPrimitive(71, treeId, pcode: 1, new Vector3(21, 22, 23)));
                var tree = await ExpectEventAsync<WorldObjectChangedEvent>(objectReader, item => item.Entity.Id == treeId);
                Assert.Equal(new Vector3(21, 22, 23), tree.Entity.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CompressedNonPrimitive(byte localId, Guid id, byte pcode, Vector3 position, ulong regionHandle = GridFixture.RegionHandle)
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

        private static byte[] CompressedObjectWithDetails(byte localId, Guid id, uint flags, byte state, byte[] extraParams, byte[] volumeParams, byte[] textureEntry, Vector3? omega = null,
            byte[]? textureAnimation = null, byte[]? particleSystem = null, byte pcode = 9)
        {
            var hasOmega = omega is not null;
            var prefix = hasOmega ? 100 : 88;
            using var tailStream = new MemoryStream();
            using (var tailWriter = new BinaryWriter(tailStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                tailWriter.Write(extraParams);
                tailWriter.Write(volumeParams);
                tailWriter.Write(textureEntry.Length);
                tailWriter.Write(textureEntry);
                if (textureAnimation is not null)
                {
                    // Flag 0x40: LLDataPacker binary block after the texture entry.
                    flags |= 0x40;
                    tailWriter.Write(textureAnimation.Length);
                    tailWriter.Write(textureAnimation);
                }

                if (particleSystem is not null)
                {
                    // Flag 0x400: the new-format PSBlock bytes ([S32][system][S32][particle]) after the animation.
                    flags |= 0x400;
                    tailWriter.Write(particleSystem);
                }
            }

            var tail = tailStream.ToArray();
            var data = new byte[prefix + tail.Length];
            id.TryWriteBytes(data, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), localId);
            data[20] = pcode;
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
            string? text = null, byte[]? textColor = null, string? mediaUrl = null, byte[]? genericData = null,
            Guid? soundId = null, float soundGain = 0, byte soundFlags = 0, float soundRadius = 0)
        {
            var textBytes = text is null ? [] : System.Text.Encoding.UTF8.GetBytes(text);
            var carriesText = (flags & 0x04) != 0;
            var textPayload = carriesText ? textBytes.Length + 1 + 4 : 0;
            var mediaBytes = mediaUrl is null ? [] : System.Text.Encoding.UTF8.GetBytes(mediaUrl);
            var mediaPayload = (flags & 0x200) != 0 ? mediaBytes.Length + 1 : 0;
            var genericBytes = genericData ?? [];
            // Flag 0x1: U32 ScratchPadSize, then an LLDataPacker binary block (S32 length + bytes).
            var genericPayload = (flags & 2) != 0 ? 1 : (flags & 1) != 0 ? 2 * sizeof(int) + genericBytes.Length : 0;
            var soundPayload = (flags & 0x10) != 0 ? 25 : 0;
            const int ExtraParamsByte = 1;
            var body = new byte[17 + 88 + genericPayload + textPayload + mediaPayload + ExtraParamsByte + soundPayload];
            BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
            body[10] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15), (ushort)(88 + genericPayload + textPayload + mediaPayload + ExtraParamsByte + soundPayload));
            var entry = body.AsSpan(17);
            id.TryWriteBytes(entry, bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[16..], localId);
            entry[20] = 9;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[64..], flags);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[84..], parent);
            BinaryPrimitives.WriteSingleLittleEndian(entry[40..], x);
            var tailOffset = 88;
            if ((flags & 2) != 0)
            {
                entry[tailOffset] = genericBytes.Length > 0 ? genericBytes[0] : (byte)0;
                tailOffset += 1;
            }
            else if ((flags & 1) != 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(entry[tailOffset..], (uint)genericBytes.Length);
                BinaryPrimitives.WriteInt32LittleEndian(entry[(tailOffset + sizeof(int))..], genericBytes.Length);
                genericBytes.CopyTo(entry[(tailOffset + 2 * sizeof(int))..]);
                tailOffset += 2 * sizeof(int) + genericBytes.Length;
            }

            if (carriesText)
            {
                var tail = entry[tailOffset..];
                textBytes.CopyTo(tail);
                tail[textBytes.Length] = 0;
                (textColor ?? [0, 0, 0, 0xFF]).CopyTo(tail[(textBytes.Length + 1)..]);
                tailOffset += textPayload;
            }

            if ((flags & 0x200) != 0)
            {
                mediaBytes.CopyTo(entry[tailOffset..]);
                entry[tailOffset + mediaBytes.Length] = 0;
                tailOffset += mediaPayload;
            }

            entry[tailOffset++] = 0; // ExtraParams count
            if ((flags & 0x10) != 0)
            {
                var soundBytes = new byte[16];
                (soundId ?? Guid.Empty).TryWriteBytes(soundBytes, bigEndian: true, out _);
                soundBytes.CopyTo(entry[tailOffset..]);
                BinaryPrimitives.WriteSingleLittleEndian(entry[(tailOffset + 16)..], soundGain);
                entry[tailOffset + 20] = soundFlags;
                BinaryPrimitives.WriteSingleLittleEndian(entry[(tailOffset + 21)..], soundRadius);
            }

            return body;
        }
        private static byte[] ObjectFull(byte localId, Guid id, Vector3 position, ObjectFlags flags, Vector3? scale = null, Quaternion? rotation = null,
            ObjectMaterial material = ObjectMaterial.Wood, PrimitiveKind kind = PrimitiveKind.Cube, uint parentLocalId = 0, ObjectClickAction clickAction = ObjectClickAction.Touch,
            byte[]? textureEntry = null, string? mediaUrl = null, byte[]? shapeBytes = null, byte[]? extraParams = null,
            string? text = null, byte[]? textColor = null, ulong regionHandle = GridFixture.RegionHandle,
            Vector3? velocity = null, Vector3? acceleration = null, Vector3? angularVelocity = null,
            byte state = 0, string? nameValues = null, uint crc = 0, byte pcode = 9, byte[]? genericData = null,
            Guid? soundId = null, Guid? soundOwnerId = null, float soundGain = 0, byte soundFlags = 0, float soundRadius = 0,
            byte[]? particleSystem = null, byte[]? textureAnimation = null)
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
            fixedBody[36] = pcode;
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
            var animation = textureAnimation ?? [];
            writer.Write(checked((byte)animation.Length)); // TextureAnim
            writer.Write(animation);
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
            writer.Write((ushort)(genericData?.Length ?? 0)); // Data
            if (genericData is not null)
            {
                writer.Write(genericData);
            }

            WriteVariableString(writer, text ?? ""); // Text
            writer.Write(textColor ?? new byte[4]); // TextColor
            WriteVariableString(writer, mediaUrl ?? "");
            writer.Write((byte)(particleSystem?.Length ?? 0)); // PSBlock
            if (particleSystem is not null)
            {
                writer.Write(particleSystem);
            }
            if (extraParams is null)
            {
                writer.Write((byte)0); // ExtraParams
            }
            else
            {
                writer.Write((byte)extraParams.Length); // ExtraParams Variable 1
                writer.Write(extraParams);
            }

            var soundBytes = new byte[16];
            (soundId ?? Guid.Empty).TryWriteBytes(soundBytes, bigEndian: true, out _);
            writer.Write(soundBytes);
            (soundOwnerId ?? Guid.Empty).TryWriteBytes(soundBytes, bigEndian: true, out _);
            writer.Write(soundBytes);
            writer.Write(soundGain);
            writer.Write(soundFlags);
            writer.Write(soundRadius);
            writer.Write(new byte[25]); // JointType, JointPivot, JointAxisOrAnchor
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
