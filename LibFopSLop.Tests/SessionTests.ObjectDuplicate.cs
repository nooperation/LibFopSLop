using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DuplicateSendsOffsetAndLocalIdAndConfirmsTheNewOwnedRoot()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var copyId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
            var offset = new Vector3(0.5f, 0, 0.25f);
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                var duplicating = client.Objects.DuplicateAsync(s_objectId, offset, selectCopy: false, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root", nextOwnerMask: 0x7FFFFFFF, ownerMask: 0x7FFFFFFF));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectDuplicate, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(69, request.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(offset.X, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(48)));
                Assert.Equal(offset.Y, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(52)));
                Assert.Equal(offset.Z, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(56)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(60)));
                Assert.Equal((byte)1, request.Body[64]);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(65)));

                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(44, copyId, new Vector3(120.5f, 130, 25.25f), ObjectFlags.OwnedByYou));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 107, ObjectPropertiesBody(copyId, GridFixture.Agent, "Copy"));
                var copy = await duplicating;
                Assert.Equal(copyId, copy.Id);
                Assert.Equal(44u, copy.LocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BatchDuplicatePacksEveryRootAndReturnsEveryOwnedCopy()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var first = Guid.Parse("10000000-0000-0000-0000-000000000001");
            var second = Guid.Parse("10000000-0000-0000-0000-000000000002");
            var firstCopy = Guid.Parse("20000000-0000-0000-0000-000000000001");
            var secondCopy = Guid.Parse("20000000-0000-0000-0000-000000000002");
            var offset = new Vector3(0.5f, 0, 0);
            using var completed = client.Subscribe<ObjectsDuplicatedEvent>();
            await using var completedReader = completed.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(40, first, new Vector3(10, 20, 25), ObjectFlags.OwnedByYou));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(41, second, new Vector3(30, 40, 25), ObjectFlags.OwnedByYou));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, update => update.Object.Id == first);
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, update => update.Object.Id == second);
                var duplicating = client.Objects.DuplicateObjectsAsync([first, second], offset, selectCopies: false, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 110, ObjectPropertiesBody(first, GridFixture.Agent, "Root", nextOwnerMask: 0x7FFFFFFF, ownerMask: 0x7FFFFFFF));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(second, GridFixture.Agent, "Root", nextOwnerMask: 0x7FFFFFFF, ownerMask: 0x7FFFFFFF));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectDuplicate, token);
                Assert.Equal(73, request.Body.Length);
                Assert.Equal(2, request.Body[64]);
                Assert.Equal(40u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(65)));
                Assert.Equal(41u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(69)));

                grid.Simulator.Send(MessageId.ObjectUpdate, 112, ObjectFull(50, firstCopy, new Vector3(10.5f, 20, 25), ObjectFlags.OwnedByYou));
                grid.Simulator.Send(MessageId.ObjectUpdate, 113, ObjectFull(51, secondCopy, new Vector3(30.5f, 40, 25), ObjectFlags.OwnedByYou));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 114, ObjectPropertiesBody(firstCopy, GridFixture.Agent, "Copy"));
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 115, ObjectPropertiesBody(secondCopy, GridFixture.Agent, "Copy"));
                var copies = await duplicating;
                Assert.Equal(2, copies.Count);
                Assert.Contains(copies, copy => copy.Id == firstCopy);
                Assert.Contains(copies, copy => copy.Id == secondCopy);
                var receipt = await ExpectEventAsync<ObjectsDuplicatedEvent>(completedReader, item => item.Copies.Count == 2);
                Assert.Equal([first, second], receipt.SourceIds);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DuplicateOnRaySendsAllRayFieldsAndReportsTimeoutWhenNoCopyArrives()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var target = Guid.Empty;
            var ray = new ObjectDuplicateRay(new Vector3(120, 130, 25), new Vector3(121, 131, 25))
            {
                BypassRaycast = true,
                RayEndIsIntersection = false,
                CopyCenters = true,
                CopyRotates = false,
                RayTargetId = target,
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                using var updates = client.Subscribe<ObjectOperationUnconfirmedEvent>();
                await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
                var duplicating = client.Objects.DuplicateOnRayAsync(s_objectId, ray, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root", nextOwnerMask: 0x7FFFFFFF, ownerMask: 0x7FFFFFFF));
                var request = await grid.Simulator.ExpectAsync(MessageId.ObjectDuplicateOnRay, token);
                Assert.Equal(101, request.Body.Length);
                Assert.Equal(ray.RayStart.X, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(48)));
                Assert.Equal(ray.RayEnd.Y, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(64)));
                Assert.Equal((byte)1, request.Body[72]);
                Assert.Equal((byte)0, request.Body[73]);
                Assert.Equal((byte)1, request.Body[74]);
                Assert.Equal((byte)0, request.Body[75]);
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(76, 16), bigEndian: true));
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(92)));
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(97)));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(20));
                var error = await Assert.ThrowsAsync<ObjectException>(() => duplicating);
                Assert.Equal("ObjectDuplicateTimedOut", error.Code);
                var unconfirmed = await ExpectEventAsync<ObjectOperationUnconfirmedEvent>(reader, item => item.Code == "ObjectDuplicateTimedOut");
                Assert.Equal(s_objectId, unconfirmed.ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DuplicateRejectsNonCopyableChildAndNonFiniteRequestsBeforeSending()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var childId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await ObserveRootAsync(grid, client, token, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.OwnedByYou));
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, new Vector3(120, 130, 25), ObjectFlags.None, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, update => update.Object.Id == childId);
                var child = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.DuplicateAsync(childId, Vector3.Zero, token));
                Assert.Equal("ObjectDuplicateRequiresRootObject", child.Code);
                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Objects.DuplicateAsync(s_objectId, new Vector3(float.NaN, 0, 0), token));

                var nonCopyable = client.Objects.DuplicateAsync(s_objectId, Vector3.Zero, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Root", ownerMask: 0x7FFFFFFF & ~(1u << 15)));
                var notCopyable = await Assert.ThrowsAsync<ObjectException>(() => nonCopyable);
                Assert.Equal("ObjectNotCopyable", notCopyable.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
