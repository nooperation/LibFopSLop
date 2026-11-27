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
                    Assert.Equal(50u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(72)));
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
        [InlineData("child")]
        [InlineData("owner")]
        [InlineData("modify")]
        public async Task DragRejectsChildrenNonOwnersAndUnmodifiableObjects(string outcome)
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
                var childId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var target = outcome == "child" ? childId : s_objectId;
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, start, ObjectFlags.None));
                if (outcome == "child")
                {
                    grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, childId, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43));
                }

                await ExpectEventAsync<ObjectChangedEvent>(reader, value => value.Object.Id == target);
                var drag = client.Objects.DragAsync(target, new Vector3(121, 131, 25.5f), token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                var owner = outcome == "owner" ? Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff") : GridFixture.Agent;
                grid.Simulator.Send(MessageId.ObjectProperties, 106, ObjectPropertiesBody(target, owner, "Object", ownerMask: outcome == "modify" ? 0u : uint.MaxValue));
                if (outcome is "owner" or "modify")
                {
                    var error = await Assert.ThrowsAsync<ObjectException>(() => drag);
                    Assert.Equal(outcome == "owner" ? "ObjectNotOwned" : "ObjectNotModifiable", error.Code);
                    return;
                }

                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(44, target, Vector3.UnitX, ObjectFlags.None, parentLocalId: 43));
                Assert.Equal("DragRequiresRootObject", (await Assert.ThrowsAsync<ObjectException>(() => drag)).Code);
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
            return new Vector3(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
        }
    }
}
