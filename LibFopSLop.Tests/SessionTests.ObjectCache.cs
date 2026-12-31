using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ObjectUpdateCachedRestoresAStoredObjectWithoutRequestingIt()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var store = new MemoryObjectCacheStore();
            var objectId = Guid.NewGuid();
            var snapshot = new WorldObjectSnapshot(
                objectId,
                GridFixture.RegionHandle,
                77,
                0,
                new Vector3(10, 20, 30),
                Quaternion.Identity,
                new Vector3(1.5f),
                ObjectFlags.CanModify,
                null)
            {
                Pcode = 9,
                Text = "cached prim",
            };
            store.Store(GridFixture.RegionHandle, 77, crc: 9001, snapshot);
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: store);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.NotNull(grid.LastHandshakeReply);
                Assert.Equal(0x05u, BinaryPrimitives.ReadUInt32LittleEndian(grid.LastHandshakeReply!.Body.AsSpan(32)));

                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 110, CachedObjects(GridFixture.RegionHandle, (77u, 9001u, 0x20u)));
                var change = await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == objectId);

                Assert.Equal(SceneChange.Added, change.Change);
                Assert.Equal("cached prim", change.Object.Text);
                Assert.Equal(new Vector3(10, 20, 30), change.Object.Position);
                Assert.Equal(1, client.Objects.ObjectCacheHits);
                Assert.Equal(0, client.Objects.ObjectCacheMisses);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NobodyWaitsForTheObjectsWhileACacheFileIsReadAgain()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var directory = Path.Combine(Path.GetTempPath(), "LibFopSLop.Tests", Guid.NewGuid().ToString("N"));
            var objectId = Guid.NewGuid();
            var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = directory, KeepsIndexOnly = true });
            cache.Store(GridFixture.RegionHandle, 77, crc: 9001, new WorldObjectSnapshot(objectId, GridFixture.RegionHandle, 77, 0,
                new Vector3(10, 20, 30), Quaternion.Identity, Vector3.One, ObjectFlags.None, null));
            cache.Flush();
            var client = grid.CreateClient(enableDisplayNames: false, objectCache: cache);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(1, cache.Slim(TimeSpan.Zero));

                bool? couldLook = null;
                cache.BeforeFileRead = _ => couldLook = Task.Run(() => client.Objects.GetObserved()).Wait(TimeSpan.FromSeconds(2));
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 110, CachedObjects(GridFixture.RegionHandle, (77u, 9001u, 0u)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == objectId);
                cache.BeforeFileRead = null;

                Assert.True(couldLook);
                Assert.Equal(1, client.Objects.ObjectCacheHits);
                Assert.Equal(1, cache.Refilled.Fills);
            }
            finally
            {
                grid.Simulator.ClosePeer();
                await client.DisposeAsync();
                cache.Dispose();
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }

        [Fact]
        public async Task ObjectUpdateCachedStaleRowsAreRequested()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var store = new MemoryObjectCacheStore();
            var snapshot = new WorldObjectSnapshot(
                Guid.NewGuid(),
                GridFixture.RegionHandle,
                78,
                0,
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                ObjectFlags.None,
                null);
            store.Store(GridFixture.RegionHandle, 78, crc: 9001, snapshot);
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: store);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 111, CachedObjects(GridFixture.RegionHandle, (78u, 9002u, 0u)));
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);

                Assert.Equal(0, client.Objects.ObjectCacheHits);
                Assert.Equal(1, client.Objects.ObjectCacheMisses);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AKillOfAnUnknownObjectKeepsItsRowAndAKillOfARootTakesItsChildren()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var store = new MemoryObjectCacheStore();
            var region = GridFixture.RegionHandle;
            var root = new WorldObjectSnapshot(Guid.NewGuid(), region, 81, 0, Vector3.One, Quaternion.Identity, Vector3.One, ObjectFlags.None, null) { Pcode = 9 };
            var child = root with { Id = Guid.NewGuid(), LocalId = 82, ParentLocalId = 81 };
            store.Store(region, 81, crc: 1, root);
            store.Store(region, 82, crc: 2, child);
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: store);
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);

                // Simulators do this at sign-in, right before they name the object in a cached update
                grid.Simulator.Send(MessageId.KillObject, 110, KilledObjectBody(81), PacketFlags.None);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 111, CachedObjects(region, (81u, 1u, 0u), (82u, 2u, 0u)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == child.Id && item.Change == SceneChange.Added);
                Assert.Equal(2, client.Objects.ObjectCacheHits);
                Assert.Equal(0, client.Objects.ObjectCacheMisses);

                grid.Simulator.Send(MessageId.KillObject, 112, KilledObjectBody(81), PacketFlags.None);
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == root.Id && item.Change == SceneChange.Removed);
                Assert.False(store.Contains(region, 81));
                Assert.False(store.Contains(region, 82));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CachedObjects(ulong regionHandle, params (uint LocalId, uint Crc, uint Flags)[] rows)
        {
            var body = new byte[11 + (rows.Length * 12)];
            BinaryPrimitives.WriteUInt64LittleEndian(body, regionHandle);
            body[10] = checked((byte)rows.Length);
            for (var index = 0; index < rows.Length; index++)
            {
                var offset = 11 + (index * 12);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), rows[index].LocalId);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 4), rows[index].Crc);
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 8), rows[index].Flags);
            }

            return body;
        }

        private sealed class MemoryObjectCacheStore : IObjectCacheStore
        {
            private readonly Lock _gate = new();
            private readonly Dictionary<(ulong Region, uint LocalId), (uint Crc, WorldObjectSnapshot Snapshot)> _rows = [];

            public bool HasEntries(ulong regionHandle)
            {
                lock (_gate)
                {
                    return _rows.Keys.Any(key => key.Region == regionHandle);
                }
            }

            public bool Contains(ulong regionHandle, uint localId)
            {
                lock (_gate)
                {
                    return _rows.ContainsKey((regionHandle, localId));
                }
            }

            public bool TryGet(ulong regionHandle, uint localId, uint crc, out WorldObjectSnapshot snapshot)
            {
                lock (_gate)
                {
                    if (_rows.TryGetValue((regionHandle, localId), out var row) == true && row.Crc == crc)
                    {
                        snapshot = row.Snapshot;
                        return true;
                    }
                }

                snapshot = null!;
                return false;
            }

            public void Store(ulong regionHandle, uint localId, uint crc, WorldObjectSnapshot snapshot)
            {
                lock (_gate)
                {
                    _rows[(regionHandle, localId)] = (crc, snapshot);
                }
            }

            public void Remove(ulong regionHandle, uint localId)
            {
                lock (_gate)
                {
                    _rows.Remove((regionHandle, localId));
                }
            }

            public void Flush()
            {
            }
        }
    }
}
