using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DeedingSendsOwnerAndGroupHeaderAndConfirmsProperties()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var groupId = Guid.Parse("dddddddd-1111-2222-3333-444444444444");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var deeding = client.Objects.DelegateToGroupAsync(s_objectId, groupId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectOwner, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(70, request.Body.Length);
                Assert.Equal((byte)0, request.Body[32]);
                // Deeding sends the viewer's null owner with the group instead of the group as owner.
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(groupId, new Guid(request.Body.AsSpan(49, 16), bigEndian: true));
                Assert.Equal((byte)1, request.Body[65]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(66)));

                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(s_objectId, Guid.Empty, "Root", group: groupId));
                var confirmed = await deeding;
                // The grid reports a group-owned object without an owner
                Assert.Equal(Guid.Empty, confirmed.OwnerId);
                Assert.Equal(groupId, confirmed.GroupId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupAndSearchSendTheirPackedFieldsAndConfirmReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var groupId = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));

                var grouping = client.Objects.SetGroupAsync(s_objectId, groupId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var groupRequest = await grid.Simulator.ExpectAsync(MessageId.ObjectGroup, token);
                Assert.Equal(53, groupRequest.Body.Length);
                Assert.Equal(groupId, new Guid(groupRequest.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal((byte)1, groupRequest.Body[48]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(groupRequest.Body.AsSpan(49)));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root", group: groupId));
                var grouped = await grouping;
                Assert.Equal(groupId, grouped.GroupId);

                var including = client.Objects.SetIncludeInSearchAsync(s_objectId, true, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 112, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var searchRequest = await grid.Simulator.ExpectAsync(MessageId.ObjectIncludeInSearch, token);
                Assert.Equal(38, searchRequest.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(searchRequest.Body.AsSpan(33)));
                Assert.Equal((byte)1, searchRequest.Body[37]);
                var refresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(refresh.Body.AsSpan(34)));
                grid.Simulator.Send(MessageId.ObjectUpdate, 113, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), (ObjectFlags)((uint)ObjectFlags.None | (1u << 15))));
                var included = await including;
                Assert.True(SimMessages.HasFlag((uint)included.Flags, 15));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task OwnershipRequestsRejectInvalidInputBeforeSending()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var childId = Guid.Parse("ffffffff-1111-2222-3333-444444444444");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Objects.SetOwnerAsync(s_objectId, GridFixture.Agent, childId, token));
                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Objects.DelegateToGroupAsync(s_objectId, Guid.Empty, token));
                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Objects.ReleaseOwnershipAsync(Guid.Empty, token));

                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, new Vector3(120, 130, 25), ObjectFlags.None, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, update => update.Object.Id == childId);
                var groupingChild = client.Objects.SetGroupAsync(childId, childId, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(childId, GridFixture.Agent, "Child"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(44, childId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou, parentLocalId: 43));
                var child = await Assert.ThrowsAsync<ObjectException>(() => groupingChild);
                Assert.Equal("ObjectGroupRequiresRootObject", child.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
