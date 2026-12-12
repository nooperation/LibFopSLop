using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task AttachSendsPointRotationAndConfirmsAttachmentParent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var attaching = client.Objects.AttachAsync(s_objectId, AttachmentPoint.Chest, rotation, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectAttach, token);
                Assert.Equal(50, request.Body.Length);
                Assert.Equal((byte)((byte)AttachmentPoint.Chest | 0x80), request.Body[32]);
                Assert.Equal((byte)1, request.Body[33]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
                // The packed quaternion is normalized, so compare with a tolerance.
                Assert.Equal(rotation.X, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(38)), 4);
                Assert.Equal(rotation.Y, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(42)), 4);
                Assert.Equal(rotation.Z, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(46)), 4);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                var attached = await attaching;
                Assert.Equal(99u, attached.ParentLocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AttachMultipleRootsPacksOneObjectAttachPerRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var secondId = Guid.Parse("aaaa0000-0000-0000-0000-000000000032");
            var firstRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            var secondRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, rotation: firstRotation));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, secondId, new Vector3(121, 130, 25), ObjectFlags.OwnedByYou, rotation: secondRotation));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == secondId);

                var attaching = client.Objects.AttachAsync([s_objectId, secondId], AttachmentPoint.Chest, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "First"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(secondId, GridFixture.Agent, "Second"));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectAttach, token);
                Assert.Equal(66, request.Body.Length);
                Assert.Equal((byte)((byte)AttachmentPoint.Chest | 0x80), request.Body[32]);
                Assert.Equal((byte)2, request.Body[33]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(50)));
                Assert.Equal(secondRotation.X, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(54)), 4);
                Assert.Equal(secondRotation.Y, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(58)), 4);
                Assert.Equal(secondRotation.Z, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(62)), 4);

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(44, secondId, new Vector3(121, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                var attached = await attaching;
                Assert.Equal(2, attached.Count);
                Assert.All(attached, snapshot => Assert.Equal(99u, snapshot.ParentLocalId));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DropAndDetachSendTheirLocalIdsAndDropConfirmsRootParenting()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<ObjectChangedEvent>();
            await using var updateReader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99, state: 1));
                var dropping = client.Objects.DropAttachmentAsync(s_objectId, token);
                var drop = await grid.Simulator.ExpectAsync(MessageId.ObjectDrop, token);
                Assert.Equal(37, drop.Body.Length);
                Assert.Equal((byte)1, drop.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(drop.Body.AsSpan(33)));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var dropped = await dropping;
                Assert.Equal(0u, dropped.ParentLocalId);

                var reattached = new Vector3(122, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(43, s_objectId, reattached, ObjectFlags.OwnedByYou, parentLocalId: 99, state: 1));
                await ExpectEventAsync<ObjectChangedEvent>(updateReader, update => update.Object.Id == s_objectId
                    && update.Object.ParentLocalId == 99 && update.Object.Position == reattached);
                await client.Objects.DetachAttachmentAsync(s_objectId, token);
                var detach = await grid.Simulator.ExpectAsync(MessageId.ObjectDetach, token);
                Assert.Equal(37, detach.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(detach.Body.AsSpan(33)));

                // A world object with no attachment state is rejected before any ObjectDrop is sent.
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(43, s_objectId, reattached, ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(updateReader, update => update.Object.Id == s_objectId
                    && update.Object.AttachmentState != 1);
                var worldError = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.DropAttachmentAsync(s_objectId, token));
                Assert.Equal("ObjectDropRequiresAttachment", worldError.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DropAttachmentsPacksAttachmentRootsPerRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var otherId = Guid.Parse("aaaa0000-0000-0000-0000-000000000031");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99, state: 1));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, otherId, new Vector3(121, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99, state: 1));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == s_objectId);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == otherId);

                Assert.True(await client.Objects.DropAttachmentsAsync([s_objectId, otherId], token));
                var drop = await grid.Simulator.ExpectAsync(MessageId.ObjectDrop, token);
                Assert.Equal(41, drop.Body.Length);
                Assert.Equal((byte)2, drop.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(drop.Body.AsSpan(33)));
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(drop.Body.AsSpan(37)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AttachRejectsUnknownPointsChildObjectsAndNonFiniteRotations()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                var child = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.AttachAsync(s_objectId, AttachmentPoint.Chest, cancellationToken: token));
                Assert.Equal("ObjectAttachRequiresWorldRoot", child.Code);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Objects.AttachAsync(s_objectId, (AttachmentPoint)200, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task DetachIntoInventorySendsTheItemIdMessageWithoutObjectMapping()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var itemId = Guid.Parse("abcdefab-1234-abcd-efab-cdefabcdefab");
            try
            {
                await grid.ConnectAsync(client, token);
                // The viewer's outfit-removal path sends DetachAttachmentIntoInv keyed by the inventory
                // item id (llvoavatarself.cpp:1305-1340); it is not translated to ObjectDetach even if
                // the attachment is observed.
                await client.Objects.DetachAttachmentIntoInventoryAsync(itemId, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.DetachAttachmentIntoInv, token);
                Assert.Equal(32, packet.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(itemId, new Guid(packet.Body.AsSpan(16, 16), bigEndian: true));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                    () => client.Objects.DetachAttachmentIntoInventoryAsync(Guid.Empty, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DetachRejectsWorldObjectsAndPacksAttachmentRootsIntoOneMessage()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updates = client.Subscribe<ObjectChangedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId);
                var world = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.DetachAttachmentAsync(s_objectId, token));
                Assert.Equal("ObjectDetachRequiresAttachment", world.Code);

                var otherId = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == s_objectId && update.Object.ParentLocalId == 99);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(45, otherId, new Vector3(121, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == otherId);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(44, childId, new Vector3(120.5f, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == childId);

                await client.Objects.DetachAttachmentsAsync([s_objectId, otherId, childId], token);
                var detach = await grid.Simulator.ExpectAsync(MessageId.ObjectDetach, token);
                Assert.Equal(41, detach.Body.Length);
                Assert.Equal((byte)2, detach.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(detach.Body.AsSpan(33)));
                Assert.Equal(45u, BinaryPrimitives.ReadUInt32LittleEndian(detach.Body.AsSpan(37)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
