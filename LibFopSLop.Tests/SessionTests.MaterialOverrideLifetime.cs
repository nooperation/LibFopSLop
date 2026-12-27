using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task KilledObjectsDropTheirMaterialOverride()
        {
            // M3: LLViewerRegion erases the override copy on kill, so a reused local id starts clean.
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var store = new OverrideObjectCacheStore();
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: store);
            try
            {
                await grid.ConnectAsync(client, token);
                using var objects = client.Subscribe<ObjectChangedEvent>();
                using var events = client.Subscribe<ObjectMaterialOverrideEvent>();
                await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var eventReader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(9, s_objectId, new Vector3(1, 2, 3), ObjectFlags.None), PacketFlags.Reliable);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Object.LocalId == 9);
                var notation = """{id:i9,te:[i0],od:[{mf:r0.2}]}""";
                grid.Simulator.Send(MessageId.GenericStreamingMessage, 121, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, notation), PacketFlags.None);
                await ExpectEventAsync<ObjectMaterialOverrideEvent>(eventReader, item => item.LocalId == 9);
                Assert.NotNull(client.Objects.GetMaterialOverride(GridFixture.RegionHandle, 9));

                // M4: the latest message is persisted with the object cache.
                Assert.True(store.TryGetMaterialOverride(GridFixture.RegionHandle, 9, out var persisted));
                Assert.Equal(notation, Encoding.UTF8.GetString(persisted));

                grid.Simulator.Send(MessageId.KillObject, 122, KilledObjectBody(9), PacketFlags.None);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, item => item.Change == SceneChange.Removed && item.Object.LocalId == 9);
                Assert.Null(client.Objects.GetMaterialOverride(GridFixture.RegionHandle, 9));
                Assert.False(store.TryGetMaterialOverride(GridFixture.RegionHandle, 9, out _));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CacheRestoredObjectsGetTheirPersistedMaterialOverride()
        {
            // M4: LLViewerRegion::applyCacheMiscExtras re-applies the cached override to a cache hit.
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var store = new OverrideObjectCacheStore();
            var objectId = Guid.NewGuid();
            var snapshot = new WorldObjectSnapshot(
                objectId,
                GridFixture.RegionHandle,
                77,
                0,
                new Vector3(10, 20, 30),
                Quaternion.Identity,
                Vector3.One,
                ObjectFlags.None,
                null)
            {
                Pcode = 9,
            };
            store.Store(GridFixture.RegionHandle, 77, crc: 9001, snapshot);
            store.StoreMaterialOverride(GridFixture.RegionHandle, 77, Encoding.UTF8.GetBytes("""{id:i77,te:[i1],od:[{rf:r0.25}]}"""));
            await using var client = grid.CreateClient(enableDisplayNames: false, objectCache: store);
            try
            {
                await grid.ConnectAsync(client, token);
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdateCached, 110, CachedObjects(GridFixture.RegionHandle, (77u, 9001u, 0u)));
                await ExpectEventAsync<ObjectChangedEvent>(reader, item => item.Object.Id == objectId);

                var restored = client.Objects.GetMaterialOverride(objectId);
                Assert.NotNull(restored);
                var face = Assert.Single(restored.Faces);
                Assert.Equal(1, face.Face);
                Assert.Equal(0.25, face.RoughnessFactor!.Value, 5);
                Assert.Equal(new MaterialOverrideStatistics(0, 1, 0, 0), client.Objects.MaterialOverrideStatistics);

                // The simulator's own message, here another one, replaces it and is counted once
                using var events = client.Subscribe<ObjectMaterialOverrideEvent>();
                await using var eventReader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                foreach (var sequence in new uint[] { 111, 112 })
                {
                    grid.Simulator.Send(MessageId.GenericStreamingMessage, sequence, StreamingBody(SimMessages.GenericStreamingGltfMaterialOverride, """{id:i77,te:[i1],od:[{rf:r0.5}]}"""), PacketFlags.None);
                    await ExpectEventAsync<ObjectMaterialOverrideEvent>(eventReader, item => item.LocalId == 77);
                }

                Assert.Equal(0.5, client.Objects.GetMaterialOverride(objectId)!.Faces[0].RoughnessFactor!.Value, 5);
                Assert.Equal(new MaterialOverrideStatistics(2, 1, 1, 1), client.Objects.MaterialOverrideStatistics);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private sealed class OverrideObjectCacheStore : IObjectCacheStore
        {
            private readonly Lock _gate = new();
            private readonly Dictionary<(ulong Region, uint LocalId), (uint Crc, WorldObjectSnapshot Snapshot)> _rows = [];
            private readonly Dictionary<(ulong Region, uint LocalId), byte[]> _overrides = [];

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
                    if (_rows.TryGetValue((regionHandle, localId), out var row) && row.Crc == crc)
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
                    _overrides.Remove((regionHandle, localId));
                }
            }

            public void StoreMaterialOverride(ulong regionHandle, uint localId, byte[]? message)
            {
                lock (_gate)
                {
                    if (message is null)
                    {
                        _overrides.Remove((regionHandle, localId));
                    }
                    else
                    {
                        _overrides[(regionHandle, localId)] = message;
                    }
                }
            }

            public bool TryGetMaterialOverride(ulong regionHandle, uint localId, out byte[] message)
            {
                lock (_gate)
                {
                    if (_overrides.TryGetValue((regionHandle, localId), out var stored))
                    {
                        message = stored;
                        return true;
                    }
                }

                message = [];
                return false;
            }

            public void Flush()
            {
            }
        }
    }
}
