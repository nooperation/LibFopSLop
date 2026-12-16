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
