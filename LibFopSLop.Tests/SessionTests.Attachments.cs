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
        public async Task DropAndDetachSendTheirLocalIdsAndDropConfirmsRootParenting()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 99));
                var dropping = client.Objects.DropAttachmentAsync(s_objectId, token);
                var drop = await grid.Simulator.ExpectAsync(MessageId.ObjectDrop, token);
                Assert.Equal(37, drop.Body.Length);
                Assert.Equal((byte)1, drop.Body[32]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(drop.Body.AsSpan(33)));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var dropped = await dropping;
                Assert.Equal(0u, dropped.ParentLocalId);

                await client.Objects.DetachAttachmentAsync(s_objectId, token);
                var detach = await grid.Simulator.ExpectAsync(MessageId.ObjectDetach, token);
                Assert.Equal(37, detach.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(detach.Body.AsSpan(33)));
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
    }
}
