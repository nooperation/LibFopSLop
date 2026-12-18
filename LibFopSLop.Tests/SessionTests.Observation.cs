using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SlowSubscriptionFailsWithoutInterruptingOtherReaders()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var events = new ClientEventHub();
            using var slow = events.Subscribe<InventoryItemRemovedEvent>(1);
            using var other = events.Subscribe<InventoryItemRemovedEvent>(2);
            var first = new InventoryItemRemovedEvent(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"));
            var second = new InventoryItemRemovedEvent(Guid.Parse("11111111-2222-3333-4444-555555555555"));
            Assert.True(events.TryWrite(first));
            Assert.True(events.TryWrite(second));
            Assert.True(events.TryComplete());

            await using var slowReader = slow.ReadAllAsync().GetAsyncEnumerator(token);
            Assert.True(await slowReader.MoveNextAsync());
            Assert.Equal(first, slowReader.Current);
            var overflow = await Assert.ThrowsAsync<InvalidOperationException>(async () => { await slowReader.MoveNextAsync(); });
            Assert.Contains("fell behind", overflow.Message);

            var delivered = new List<InventoryItemRemovedEvent>();
            await foreach (var update in other.ReadAllAsync(token))
            {
                delivered.Add(update);
            }

            Assert.Equal([first, second], delivered);
        }

        [Fact]
        public void TypedSubscriptionsOnlyReceiveTheirTypesAndFollowSubscribeChanges()
        {
            var events = new ClientEventHub();
            var removed = new InventoryItemRemovedEvent(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef"));
            using var everything = events.Subscribe<ClientEvent>(8);
            var typed = events.Subscribe<InventoryItemRemovedEvent>(8);
            using var unrelated = events.Subscribe<AvatarChangedEvent>(8);

            Assert.True(events.TryWrite(removed));
            // The per-type cache is rebuilt when the subscriber set changes: a late subscriber and an
            // unsubscribed one must both be honoured on the next publish of an already-seen type.
            using var late = events.Subscribe<InventoryItemRemovedEvent>(8);
            typed.Dispose();
            Assert.True(events.TryWrite(removed));

            Assert.True(everything.ReadAsync().IsCompletedSuccessfully);
            Assert.True(everything.ReadAsync().IsCompletedSuccessfully);
            Assert.True(late.ReadAsync().IsCompletedSuccessfully);
            Assert.False(late.ReadAsync().IsCompleted);
            Assert.False(unrelated.ReadAsync().IsCompleted);
        }

        [Fact]
        public async Task KillObjectIgnoresTheAgentsOwnAvatarRow()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            await using var reader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, Full(42, GridFixture.Agent, 47, 100));
                await ExpectEventAsync<AvatarChangedEvent>(reader, update => update.Change == SceneChange.Added);
                grid.Simulator.Send(MessageId.KillObject, 105, [1, 42, 0, 0, 0]);
                var terse = new byte[74];
                BinaryPrimitives.WriteUInt64LittleEndian(terse, GridFixture.RegionHandle);
                terse[10] = 1;
                terse[11] = 60;
                terse[12] = 42;
                terse[17] = 1;
                BinaryPrimitives.WriteSingleLittleEndian(terse.AsSpan(34), 140);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 106, terse);
                var moved = await ExpectEventAsync<AvatarChangedEvent>(reader, update => update.Change == SceneChange.Moved);
                Assert.Equal(new Vector3(140, 0, 0), moved.Entity.Position);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static byte[] Full(byte localId, Guid id, byte type, float x)
            {
                var avatar = type == 47;
                var body = new byte[avatar ? 240 : 224];
                BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
                body[10] = 1;
                body[11] = localId;
                id.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
                body[36] = type;
                body[51] = avatar ? (byte)76 : (byte)60;
                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(avatar ? 68 : 52), x);
                return body;
            }
        }

        [Fact]
        public async Task IndependentSubscriptionsSeeSceneLifecycleAndInventoryRemoval()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var scene = client.Subscribe<SceneEntityChangedEvent>();
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            using var removals = client.Subscribe<InventoryItemRemovedEvent>();
            await using var all = scene.ReadAllAsync().GetAsyncEnumerator(token);
            await using var avatarOnly = avatars.ReadAllAsync().GetAsyncEnumerator(token);
            await using var removedItems = removals.ReadAllAsync().GetAsyncEnumerator(token);
            var avatarId = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
            var objectId = Guid.Parse("11111111-2222-3333-4444-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, Full(42, avatarId, 47, 100));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, Full(43, objectId, 9, 120));
                var added = await ExpectEventAsync<AvatarChangedEvent>(avatarOnly, _ => true);
                var expectedAvatar = new SceneEntity(avatarId, GridFixture.RegionHandle, 42, 0, new Vector3(100, 0, 0))
                {
                    Rotation = Quaternion.Identity,
                    Velocity = Vector3.Zero,
                    Acceleration = Vector3.Zero,
                    AngularVelocity = Vector3.Zero,
                    // The 76-byte avatar ObjectData leads with a CollisionPlane; this fixture's is all zero.
                    FootPlane = Vector4.Zero,
                };
                Assert.Equal(new AvatarChangedEvent(SceneChange.Added, expectedAvatar, null), added);
                Assert.True(await all.MoveNextAsync());
                Assert.Equal(added, all.Current);
                Assert.True(await all.MoveNextAsync());
                var worldAdded = Assert.IsType<WorldObjectChangedEvent>(all.Current);
                Assert.Equal(SceneChange.Added, worldAdded.Change);
                Assert.Equal(objectId, worldAdded.Entity.Id);
                Assert.Equal(new Vector3(120, 0, 0), worldAdded.Entity.Position);

                var terse = new byte[74];
                BinaryPrimitives.WriteUInt64LittleEndian(terse, GridFixture.RegionHandle);
                terse[10] = 1;
                terse[11] = 60;
                terse[12] = 42;
                terse[17] = 1;
                BinaryPrimitives.WriteSingleLittleEndian(terse.AsSpan(34), 130);
                BinaryPrimitives.WriteUInt16LittleEndian(terse.AsSpan(58), 32768);
                BinaryPrimitives.WriteUInt16LittleEndian(terse.AsSpan(60), 32768);
                BinaryPrimitives.WriteUInt16LittleEndian(terse.AsSpan(62), ushort.MaxValue);
                BinaryPrimitives.WriteUInt16LittleEndian(terse.AsSpan(64), 32768);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 106, terse);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, Full(42, avatarId, 47, 130));
                grid.Simulator.Send(MessageId.KillObject, 108, [2, 42, 0, 0, 0, 43, 0, 0, 0]);
                var movedAvatar = await ExpectEventAsync<AvatarChangedEvent>(avatarOnly, _ => true);
                Assert.Equal(SceneChange.Moved, movedAvatar.Change);
                Assert.Equal(new Vector3(130, 0, 0), movedAvatar.Entity.Position);
                Assert.Equal(added.Entity, movedAvatar.Previous);
                var rotatedHeading = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
                Assert.True(MathF.Abs(Quaternion.Dot(rotatedHeading, movedAvatar.Entity.Rotation!.Value)) > 0.999f);
                var resetAvatar = await ExpectEventAsync<AvatarChangedEvent>(avatarOnly, _ => true);
                Assert.Equal(SceneChange.Moved, resetAvatar.Change);
                Assert.Equal(Quaternion.Identity, resetAvatar.Entity.Rotation);
                Assert.Equal(movedAvatar.Entity, resetAvatar.Previous);
                Assert.Equal(SceneChange.Updated, (await ExpectEventAsync<AvatarChangedEvent>(avatarOnly, _ => true)).Change);
                Assert.Equal(SceneChange.Removed, (await ExpectEventAsync<AvatarChangedEvent>(avatarOnly, _ => true)).Change);
                var worldRemoved = await ExpectEventAsync<WorldObjectChangedEvent>(all, update => update.Change == SceneChange.Removed);
                Assert.Equal(worldAdded.Entity, worldRemoved.Entity);

                var removal = new byte[49];
                GridFixture.Agent.TryWriteBytes(removal, bigEndian: true, out _);
                GridFixture.Session.TryWriteBytes(removal.AsSpan(16), bigEndian: true, out _);
                removal[32] = 1;
                objectId.TryWriteBytes(removal.AsSpan(33), bigEndian: true, out _);
                grid.Simulator.Send((MessageId)0xFFFF010E, 109, removal);
                Assert.Equal(new InventoryItemRemovedEvent(objectId), await ExpectEventAsync<InventoryItemRemovedEvent>(removedItems, _ => true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static byte[] Full(byte localId, Guid id, byte type, float x)
            {
                var avatar = type == 47;
                var body = new byte[avatar ? 240 : 224];
                BinaryPrimitives.WriteUInt64LittleEndian(body, GridFixture.RegionHandle);
                body[10] = 1;
                body[11] = localId;
                id.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
                body[36] = type;
                body[51] = avatar ? (byte)76 : (byte)60;
                BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(avatar ? 68 : 52), x);
                return body;
            }
        }

        [Fact]
        public async Task KillObjectRemovesLinkedChildrenAndUnparentsSeatedAvatars()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            var rootId = Guid.Parse("aaaa0000-0000-0000-0000-000000000010");
            var childId = Guid.Parse("aaaa0000-0000-0000-0000-000000000011");
            var avatarId = Guid.Parse("aaaa0000-0000-0000-0000-000000000012");
            var unlinkedId = Guid.Parse("aaaa0000-0000-0000-0000-000000000013");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(50, rootId, new Vector3(10, 10, 10), ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(51, childId, new Vector3(10, 10, 10), ObjectFlags.None, parentLocalId: 50));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, SeatedAvatarBody(avatarId, 50, localId: 52));
                // A prim that was linked to the root and then unlinked must survive the root's death:
                // the parent → children index has to follow the re-parent.
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(53, unlinkedId, new Vector3(12, 10, 10), ObjectFlags.None, parentLocalId: 50));
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == unlinkedId && item.ParentLocalId == 50), token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, ObjectFull(53, unlinkedId, new Vector3(12, 10, 10), ObjectFlags.None));
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == unlinkedId && item.ParentLocalId == 0), token);
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == childId), token);
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader, item => item.Entity.Id == avatarId);

                grid.Simulator.Send(MessageId.KillObject, 110, [1, 50, 0, 0, 0]);
                var removed = new HashSet<Guid>();
                while (removed.Count < 2)
                {
                    var change = await ExpectEventAsync<ObjectChangedEvent>(objectReader, item =>
                        item.Change == SceneChange.Removed && (item.Object.Id == rootId || item.Object.Id == childId));
                    removed.Add(change.Object.Id);
                }

                // The seated avatar is unparented but is not removed when its seat dies.
                var freed = await ExpectEventAsync<AvatarChangedEvent>(avatarReader, item => item.Entity.Id == avatarId && item.Entity.ParentLocalId == 0);
                Assert.Equal(0u, freed.Entity.ParentLocalId);
                Assert.DoesNotContain(client.Objects.GetObserved(), item => item.Id == childId || item.Id == rootId);
                Assert.Contains(client.Objects.GetObserved(), item => item.Id == unlinkedId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FullAvatarUpdateCarriesNameValuePairs()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            await using var reader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            var avatarId = Guid.Parse("aaaa3333-4444-5555-6666-777777777777");
            try
            {
                await grid.ConnectAsync(client, token);
                // The simulator sends FirstName/LastName/Title in the avatar ObjectUpdate's NameValue
                // block; the scene snapshot must carry them (the roster reads Title for the name tag).
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(
                    43,
                    avatarId,
                    new Vector3(120, 130, 25),
                    ObjectFlags.None,
                    pcode: 47,
                    nameValues: "FirstName STRING RW S Test\nLastName STRING RW S Avatar\nTitle STRING RW S Bad Coders Member"));
                var changed = await ExpectEventAsync<AvatarChangedEvent>(reader, item => item.Entity.Id == avatarId);
                Assert.NotNull(changed.Entity.NameValues);
                Assert.Equal("Bad Coders Member", changed.Entity.NameValues!["Title"]);
                Assert.Equal("Test", changed.Entity.NameValues!["FirstName"]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void InventoryDiffDistinguishesMovementMetadataAndLeavingTheScope()
        {
            var id = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
            var destination = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var original = new InventoryItem(id, GridFixture.Agent, "Before", "", 6, 6, 0);
            var updated = original with { ParentId = destination, Name = "After" };
            var empty = new Dictionary<Guid, InventoryItem>();
            var before = new Dictionary<Guid, InventoryItem> { [id] = original };
            var after = new Dictionary<Guid, InventoryItem> { [id] = updated };

            Assert.Equal(new InventoryItemChangedEvent(InventoryItemChange.Added, original, null), Assert.Single(InventoryObservation.Compare(empty, before)));
            Assert.Equal(new InventoryItemChangedEvent[]
            {
                new(InventoryItemChange.Moved, updated, original),
                new(InventoryItemChange.Updated, updated, original),
            }, InventoryObservation.Compare(before, after));
            Assert.Equal(new InventoryItemChangedEvent(InventoryItemChange.LeftScope, updated, updated), Assert.Single(InventoryObservation.Compare(after, empty)));
        }
    }
}
