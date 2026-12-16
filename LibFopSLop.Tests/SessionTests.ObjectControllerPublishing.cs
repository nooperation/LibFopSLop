using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static ObjectController CreatePublishingController(Action<ClientEvent> publish)
        {
            return new ObjectController(
                () => throw new InvalidOperationException("These tests never log in."),
                () => Guid.Empty,
                CancellationToken.None,
                TimeProvider.System,
                (message, body, token) => Task.CompletedTask,
                (region, message, body, reliable, token) => Task.CompletedTask,
                publish);
        }

        [Fact]
        public void ObjectEventsArePublishedAfterTheControllerLockIsReleased()
        {
            var region = GridFixture.RegionHandle;
            ObjectController? controller = null;
            var observedFromOtherThread = new List<WorldObjectSnapshot?>();
            var completedInTime = new List<bool>();
            controller = CreatePublishingController(update =>
            {
                if (update is not ObjectChangedEvent changed)
                {
                    return;
                }

                // Before the fix the handler ran under ObjectController._gate, so a reader on another thread (the UI or
                // render thread querying Objects) blocked until the handler returned: this wait timed out.
                var query = Task.Run(() => controller!.TryGetObserved(changed.Object.Id, out var state) == true ? state : null);
                completedInTime.Add(query.Wait(TimeSpan.FromSeconds(10)));
                observedFromOtherThread.Add(query.IsCompletedSuccessfully == true ? query.Result : null);
            });

            controller.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(21, s_objectId, new Vector3(10, 20, 30), ObjectFlags.None), 0, []), region);
            controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 2, ObjectTerse(21, new Vector3(11, 20, 30), Quaternion.Identity), 0, []), region);
            controller.ApplyNameValues(s_objectId, ["Label STRING RW SV hello"], remove: false);

            Assert.Equal(new[] { true, true, true }, completedInTime);
            // The other thread already sees the state the event describes.
            Assert.Equal(new Vector3(10, 20, 30), observedFromOtherThread[0]?.Position);
            Assert.Equal(new Vector3(11, 20, 30), observedFromOtherThread[1]?.Position);
            Assert.Equal("hello", observedFromOtherThread[2]?.NameValues?["Label"]);
        }

        [Fact]
        public void ObjectEventsKeepTheirOrderAcrossConcurrentWriters()
        {
            var region = GridFixture.RegionHandle;
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            ObjectController? controller = null;
            var published = new ConcurrentQueue<(SceneChange Change, Guid Id, float X, bool StateMatches)>();
            controller = CreatePublishingController(update =>
            {
                if (update is ObjectChangedEvent changed)
                {
                    // No other writer runs between a state change and its event, so the stored snapshot is the
                    // event's own instance when the event is delivered.
                    var matches = controller!.TryGetObserved(changed.Object.Id, out var state) == true
                        && ReferenceEquals(state, changed.Object) == true;
                    published.Enqueue((changed.Change, changed.Object.Id, changed.Object.Position?.X ?? float.NaN, matches));
                }
            });

            controller.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(31, first, new Vector3(0, 1, 1), ObjectFlags.None), 0, []), region);
            controller.Observe(new Packet(MessageId.ObjectUpdate, 2, ObjectFull(32, second, new Vector3(0, 2, 2), ObjectFlags.None), 0, []), region);

            const int updates = 200;
            using var start = new Barrier(2);
            void Move(uint localId, uint firstSequence)
            {
                start.SignalAndWait();
                for (var index = 1; index <= updates; index++)
                {
                    var body = ObjectTerse(localId, new Vector3(index, localId, 1), Quaternion.Identity);
                    controller!.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, firstSequence + (uint)index, body, 0, []), region);
                }
            }

            var left = Task.Run(() => Move(31, 100));
            var right = Task.Run(() => Move(32, 1000));
            Assert.True(Task.WaitAll(new[] { left, right }, TimeSpan.FromSeconds(30)));

            controller.Observe(new Packet(MessageId.KillObject, 5000, RemovedObject(31), 0, []), region);

            var events = published.ToArray();
            Assert.Equal((SceneChange.Added, first), (events[0].Change, events[0].Id));
            Assert.Equal((SceneChange.Added, second), (events[1].Change, events[1].Id));
            foreach (var id in new[] { first, second })
            {
                var moves = events.Where(item => item.Id == id && item.Change == SceneChange.Moved).ToArray();
                Assert.Equal(Enumerable.Range(1, updates).Select(index => (float)index), moves.Select(item => item.X));
                Assert.All(moves, item => Assert.True(item.StateMatches));
            }

            Assert.Equal((SceneChange.Removed, first), (events[^1].Change, events[^1].Id));
            Assert.Equal(2 + (2 * updates) + 1, events.Length);
        }

        [Fact]
        public void IdenticalTextureEntryBytesShareOneArray()
        {
            var region = GridFixture.RegionHandle;
            var controller = CreatePublishingController(_ => { });
            byte[] entry = [0x10, 0x20, 0x30, 0x40, 0x50, 0x60];

            controller.Observe(new Packet(MessageId.ObjectUpdate, 1, ObjectFull(41, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None, textureEntry: [.. entry]), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var added));
            Assert.Equal(entry, added.TextureEntry);

            // A repeated full update with the same bytes (a fresh packet buffer) reuses the stored array.
            controller.Observe(new Packet(MessageId.ObjectUpdate, 2, ObjectFull(41, s_objectId, new Vector3(1, 2, 4), ObjectFlags.None, textureEntry: [.. entry]), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var repeated));
            Assert.NotSame(added, repeated);
            Assert.Same(added.TextureEntry, repeated.TextureEntry);

            // So do terse updates that repeat the entry, and terse updates without one keep it.
            controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 3, ObjectTerse(41, new Vector3(1, 2, 5), Quaternion.Identity, textureEntry: [.. entry]), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var terse));
            Assert.Same(added.TextureEntry, terse.TextureEntry);
            controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 4, ObjectTerse(41, new Vector3(1, 2, 6), Quaternion.Identity), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var withoutEntry));
            Assert.Same(added.TextureEntry, withoutEntry.TextureEntry);

            // Different bytes get their own copy, and the old array is left untouched.
            byte[] changed = [0x10, 0x20, 0x30, 0x40, 0x50, 0x61];
            controller.Observe(new Packet(MessageId.ImprovedTerseObjectUpdate, 5, ObjectTerse(41, new Vector3(1, 2, 7), Quaternion.Identity, textureEntry: changed), 0, []), region);
            Assert.True(controller.TryGetObserved(s_objectId, out var recoloured));
            Assert.NotSame(added.TextureEntry, recoloured.TextureEntry);
            Assert.NotSame(changed, recoloured.TextureEntry);
            Assert.Equal(changed, recoloured.TextureEntry);
            Assert.Equal(entry, added.TextureEntry);
        }

        [Fact]
        public void ShareTextureEntryPrefersPreviousThenStoredThenCopies()
        {
            byte[] previous = [1, 2, 3];
            byte[] stored = [4, 5, 6];
            Assert.Same(previous, ObjectController.ShareTextureEntry([1, 2, 3], previous, stored));
            Assert.Same(stored, ObjectController.ShareTextureEntry([4, 5, 6], previous, stored));
            Assert.Same(previous, ObjectController.ShareTextureEntry([1, 2, 3], previous, previous));
            // Same prefix but a different length is not a match.
            var longer = ObjectController.ShareTextureEntry([1, 2, 3, 4], previous, stored);
            Assert.NotSame(previous, longer);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, longer);
            var copied = ObjectController.ShareTextureEntry([7], null, null);
            Assert.Equal(new byte[] { 7 }, copied);
        }
    }
}
