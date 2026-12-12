using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DragStreamsGrabUpdatesAndRequiresObservedRootMovementBeforeRelease()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var drags = client.Subscribe<ObjectDraggedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var receipts = drags.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var start = new Vector3(120, 130, 25);
                var destination = new Vector3(121, 131, 25.5f);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var drag = client.Objects.DragAsync(s_objectId, destination, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                var grab = await grid.Simulator.ExpectAsync(MessageId.ObjectGrab, token);
                Assert.Equal(113, grab.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(grab.Body.AsSpan(32)));
                Assert.Equal(Vector3.Zero, ReadVector(grab.Body.AsSpan(36)));
                Assert.Equal((byte)1, grab.Body[48]);
                Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(grab.Body.AsSpan(73)));
                grid.Simulator.Ack(107, grab.Sequence);
                for (var step = 1; step <= 3; step++)
                {
                    var update = await grid.Simulator.ExpectAsync(MessageId.ObjectGrabUpdate, token);
                    Assert.Equal(141, update.Body.Length);
                    Assert.Equal(s_objectId, new Guid(update.Body.AsSpan(32, 16), bigEndian: true));
                    Assert.Equal(Vector3.Zero, ReadVector(update.Body.AsSpan(48)));
                    var expected = Vector3.Lerp(start, destination, step / 3f);
                    Assert.Equal(expected, ReadVector(update.Body.AsSpan(60)));
                    Assert.Equal(step == 1 ? 0u : 100u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(72)));
                    Assert.Equal((byte)1, update.Body[76]);
                    grid.Simulator.Ack(108 + (uint)step, update.Sequence);
                    await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(100));
                }

                var release = await grid.Simulator.ExpectAsync(MessageId.ObjectDeGrab, token);
                Assert.Equal(101, release.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(release.Body.AsSpan(32)));
                var refresh = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(refresh.Body.AsSpan(34)));
                Assert.False(drag.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 112, ObjectFull(43, s_objectId, destination, ObjectFlags.None));
                var confirmed = await drag;
                Assert.Equal(destination, confirmed.Position);
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal(s_objectId, receipts.Current.ObjectId);
                Assert.Equal(destination, receipts.Current.RequestedDestination);
                Assert.Equal(destination, receipts.Current.Result.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StreamingGrabSendsGrabUpdatesAndTheReleaseTouchForTheClickedPart()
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
                var start = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                // BeginGrab sends ObjectGrab immediately after a fresh state read, without the selection/
                // property handshake DragAsync performs; the release is the touch a scripted object
                // receives for a click.
                var begin = client.Objects.BeginGrabAsync(s_objectId, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(34)));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                var grabbed = await begin;
                Assert.Equal(s_objectId, grabbed.ObjectId);
                Assert.Equal(43u, grabbed.LocalId);
                Assert.Equal(s_objectId, grabbed.RootId);
                Assert.Equal(Vector3.Zero, grabbed.GrabOffset);
                var grab = await grid.Simulator.ExpectAsync(MessageId.ObjectGrab, token);
                Assert.Equal(113, grab.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(grab.Body.AsSpan(32)));
                Assert.Equal(Vector3.Zero, ReadVector(grab.Body.AsSpan(36)));

                var target = start + new Vector3(1, 0, 0.5f);
                await client.Objects.UpdateGrabAsync(grabbed, target, token);
                var update = await grid.Simulator.ExpectAsync(MessageId.ObjectGrabUpdate, token);
                Assert.Equal(141, update.Body.Length);
                Assert.Equal(s_objectId, new Guid(update.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(Vector3.Zero, ReadVector(update.Body.AsSpan(48)));
                Assert.Equal(target, ReadVector(update.Body.AsSpan(60)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(72)));
                Assert.Equal((byte)1, update.Body[76]);

                await client.Objects.EndGrabAsync(grabbed, token);
                var release = await grid.Simulator.ExpectAsync(MessageId.ObjectDeGrab, token);
                Assert.Equal(101, release.Body.Length);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(release.Body.AsSpan(32)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DragReleasesTheGrabAndTimesOutWhenObservedStateNeverMoves()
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
                var start = new Vector3(120, 130, 25);
                var destination = new Vector3(121, 131, 25.5f);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var drag = client.Objects.DragAsync(s_objectId, destination, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                await grid.Simulator.ExpectAsync(MessageId.ObjectGrab, token);
                for (var step = 1; step <= 3; step++)
                {
                    await grid.Simulator.ExpectAsync(MessageId.ObjectGrabUpdate, token);
                    await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(100));
                }

                await grid.Simulator.ExpectAsync(MessageId.ObjectDeGrab, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(200));
                grid.Clock.Advance(TimeSpan.FromSeconds(20));
                Assert.Equal("ObjectDragReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => drag)).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("owner")]
        [InlineData("modify")]
        public async Task DragRejectsNonOwnersAndUnmodifiableObjects(string outcome)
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
                var start = new Vector3(120, 130, 25);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == s_objectId);
                var drag = client.Objects.DragAsync(s_objectId, new Vector3(121, 131, 25.5f), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var owner = outcome == "owner" ? Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff") : GridFixture.Agent;
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(s_objectId, owner, "Object", ownerMask: outcome == "modify" ? 0u : uint.MaxValue));
                var error = await Assert.ThrowsAsync<ObjectException>(() => drag);
                Assert.Equal(outcome == "owner" ? "ObjectNotOwned" : "ObjectNotMovable", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DragCanGrabALinkedChildWithTheRootRelativeOffset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            using var drags = client.Subscribe<ObjectDraggedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var receipts = drags.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var rootStart = new Vector3(120, 130, 25);
                // Linked children store Position in the root's frame, so the part sits at +0.5m X in world space.
                var childStart = new Vector3(0.5f, 0, 0);
                var childWorld = rootStart + childStart;
                var destination = childWorld + new Vector3(0.5f, 0.5f, 0);
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, rootStart, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, childStart, ObjectFlags.None, parentLocalId: 43));
                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == childId);
                var drag = client.Objects.DragAsync(childId, destination, token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(childId, GridFixture.Agent, "Child"));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(44, childId, childStart, ObjectFlags.None, parentLocalId: 43));
                var grab = await grid.Simulator.ExpectAsync(MessageId.ObjectGrab, token);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(grab.Body.AsSpan(32)));
                Assert.Equal(-childStart, ReadVector(grab.Body.AsSpan(36)));
                grid.Simulator.Ack(108, grab.Sequence);
                var movedRoot = rootStart + (destination - childWorld);
                for (var step = 1; step <= 3; step++)
                {
                    var update = await grid.Simulator.ExpectAsync(MessageId.ObjectGrabUpdate, token);
                    Assert.Equal(childId, new Guid(update.Body.AsSpan(32, 16), bigEndian: true));
                    Assert.Equal(-childStart, ReadVector(update.Body.AsSpan(48)));
                    // The viewer starts the cursor at the root center even when the pick is a child part.
                    Assert.Equal(Vector3.Lerp(rootStart, movedRoot, step / 3f), ReadVector(update.Body.AsSpan(60)));
                    grid.Simulator.Ack(109 + (uint)step, update.Sequence);
                    await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(100));
                }

                var release = await grid.Simulator.ExpectAsync(MessageId.ObjectDeGrab, token);
                Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(release.Body.AsSpan(32)));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 113, ObjectFull(43, s_objectId, movedRoot, ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 114, ObjectFull(44, childId, childStart, ObjectFlags.None, parentLocalId: 43));
                var confirmed = await drag;
                Assert.Equal(childStart, confirmed.Position);
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal(childId, receipts.Current.ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("empty-id")]
        [InlineData("nan")]
        [InlineData("outside")]
        public async Task DragRejectsInvalidInputBeforeConnecting(string invalid)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                var destination = invalid switch
                {
                    "nan" => new Vector3(float.NaN, 0, 0),
                    "outside" => new Vector3(300, 0, 0),
                    _ => new Vector3(120, 130, 25),
                };
                _ = client.Objects.DragAsync(invalid == "empty-id" ? Guid.Empty : s_objectId, destination, TestContext.Current.CancellationToken);
            });
        }

        private static async Task AdvanceDelayAsync(NameGrid grid, CancellationToken token, TimeSpan delay)
        {
            while (grid.Clock.HasOneShotTimer(delay) == false)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }

            grid.Clock.Advance(delay);
        }

        private static Vector3 ReadVector(ReadOnlySpan<byte> bytes)
        {
            return new Vector3(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
        }
    }
}
