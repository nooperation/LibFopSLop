using System.Globalization;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class ObjectDiskCacheTests
    {
        [Fact]
        public void UnchangedCrcStoresDoNotDirtyTheRegion()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E80000012CUL;
                var snapshot = CreateSnapshot(handle);
                var path = Path.Combine(root, $"{handle:X16}.objects.gz");
                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                cache.Store(handle, snapshot.LocalId, crc: 4242, snapshot);
                cache.Flush();
                Assert.True(File.Exists(path));
                File.Delete(path);

                // The simulator re-sends a full update with the same CRC: the cached row already restores it,
                // so nothing is dirty and an explicit flush writes no file.
                cache.Store(handle, snapshot.LocalId, crc: 4242, snapshot with { Text = "re-sent" });
                cache.Flush();
                Assert.False(File.Exists(path));
                Assert.True(cache.TryGet(handle, snapshot.LocalId, 4242, out _));

                // A changed CRC replaces the row and is written by the next flush.
                cache.Store(handle, snapshot.LocalId, crc: 4243, snapshot);
                cache.Flush();
                Assert.True(File.Exists(path));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void RoundTripsRegionSnapshotsAcrossInstances()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E80000012CUL;
                var snapshot = CreateSnapshot(handle);
                using (var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.False(cache.HasEntries(handle));
                    cache.Store(handle, snapshot.LocalId, crc: 4242, snapshot);
                    Assert.True(cache.HasEntries(handle));
                    Assert.True(cache.TryGet(handle, snapshot.LocalId, 4242, out var stored));

                    Assert.Equal(snapshot.Id, stored.Id);
                    Assert.Equal(snapshot.Position, stored.Position);
                    Assert.Equal(snapshot.Rotation, stored.Rotation);
                    Assert.Equal(snapshot.Scale, stored.Scale);
                    Assert.Equal(snapshot.Text, stored.Text);
                    Assert.Equal(snapshot.TextureEntry, stored.TextureEntry);
                    Assert.Equal(snapshot.GenericData.ToArray(), stored.GenericData.ToArray());
                    Assert.Equal(snapshot.Shape?.PathCurve, stored.Shape?.PathCurve);
                    Assert.Equal(snapshot.NameValues?["hello"], stored.NameValues?["hello"]);
                    Assert.False(cache.TryGet(handle, snapshot.LocalId, 4243, out _));
                }

                using (var reopened = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.True(reopened.HasEntries(handle));
                    Assert.True(reopened.TryGet(handle, snapshot.LocalId, 4242, out var reloaded));
                    Assert.Equal(snapshot.Id, reloaded.Id);
                    Assert.Equal(snapshot.Position, reloaded.Position);
                    Assert.Equal(snapshot.Rotation, reloaded.Rotation);
                    Assert.Equal(snapshot.TextureEntry, reloaded.TextureEntry);

                    reopened.Remove(handle, snapshot.LocalId);
                    Assert.False(reopened.HasEntries(handle));
                }

                using (var afterRemove = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.False(afterRemove.HasEntries(handle));
                }
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void RowsStoredUnderAnotherRegionCacheIdAreDiscarded()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E80000012EUL;
                var snapshot = CreateSnapshot(handle);
                var cacheId = Guid.NewGuid();
                using (var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.False(cache.HasEntries(handle, cacheId));
                    cache.Store(handle, snapshot.LocalId, crc: 4242, snapshot);
                    Assert.True(cache.Contains(handle, snapshot.LocalId));
                    Assert.False(cache.Contains(handle, snapshot.LocalId + 1));
                }

                // The same CacheID keeps the persisted rows (LLVOCache::readFromCache accepts the file).
                using (var same = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.True(same.HasEntries(handle, cacheId));
                    Assert.True(same.TryGet(handle, snapshot.LocalId, 4242, out _));
                }

                // A different CacheID (simulator restart) drops every row before the handshake reply is built.
                using (var changed = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.False(changed.HasEntries(handle, Guid.NewGuid()));
                    Assert.False(changed.TryGet(handle, snapshot.LocalId, 4242, out _));
                    Assert.False(changed.Contains(handle, snapshot.LocalId));
                }

                using (var reopened = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    Assert.False(reopened.HasEntries(handle, cacheId));
                }
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void CorruptFilesBehaveLikeAnEmptyCache()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E80000012DUL;
                var path = Path.Combine(root, $"{handle:X16}.objects.gz");
                Directory.CreateDirectory(root);
                File.WriteAllBytes(path, "not an object cache"u8.ToArray());

                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                Assert.False(cache.HasEntries(handle));
                Assert.False(cache.TryGet(handle, 7, 1, out _));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public async Task StoresAndRemovalsDoNotWaitForARegionFileBeingRead()
        {
            // The session thread stores rows while holding the object lock the interface thread needs; a
            // neighbour's file being read (seconds on a slow machine) must not hold it up, and what it stored or
            // removed meanwhile wins over the file.
            var root = NewDirectory();
            try
            {
                var loading = 0x000003E80000012EUL;
                var other = 0x000003E80000012FUL;
                var kept = CreateSnapshot(loading) with { LocalId = 21 };
                var replaced = CreateSnapshot(loading) with { LocalId = 22 };
                var removed = CreateSnapshot(loading) with { LocalId = 23 };
                using (var seed = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    seed.Store(loading, kept.LocalId, crc: 1, kept);
                    seed.Store(loading, replaced.LocalId, crc: 2, replaced);
                    seed.Store(loading, removed.LocalId, crc: 3, removed);
                    seed.StoreMaterialOverride(loading, kept.LocalId, [7, 7]);
                    seed.StoreMaterialOverride(loading, replaced.LocalId, [8, 8]);
                }

                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                using var reading = new ManualResetEventSlim(false);
                using var release = new ManualResetEventSlim(false);
                cache.BeforeFileRead = handle =>
                {
                    if (handle == loading)
                    {
                        reading.Set();
                        Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
                    }
                };

                var handshake = Task.Run(() => cache.HasEntries(loading));
                Assert.True(reading.Wait(TimeSpan.FromSeconds(30)));

                var added = CreateSnapshot(loading) with { LocalId = 24 };
                var session = Task.Run(() =>
                {
                    cache.Store(other, 17, crc: 9, CreateSnapshot(other));
                    cache.Store(loading, replaced.LocalId, crc: 20, replaced with { Text = "newer" });
                    cache.Store(loading, added.LocalId, crc: 4, added);
                    cache.Remove(loading, removed.LocalId);
                    cache.StoreMaterialOverride(loading, replaced.LocalId, null);
                    return cache.TryGet(other, 17, 9, out _);
                });
                Assert.Same(session, await Task.WhenAny(session, Task.Delay(TimeSpan.FromSeconds(10))));
                Assert.True(await session);

                // A lookup in the region being read, and a flush of it, wait for the read instead of answering
                // from (or writing) the rows stored so far.
                var lookup = Task.Run(() => cache.TryGet(loading, kept.LocalId, 1, out _));
                var flush = Task.Run(cache.Flush);
                await Task.Delay(100);
                Assert.False(lookup.IsCompleted);
                Assert.False(flush.IsCompleted);

                release.Set();
                Assert.True(await handshake);
                Assert.True(await lookup);
                await flush;

                Assert.True(cache.TryGet(loading, replaced.LocalId, 20, out var newer));
                Assert.Equal("newer", newer.Text);
                Assert.False(cache.TryGet(loading, replaced.LocalId, 2, out _));
                Assert.True(cache.TryGet(loading, added.LocalId, 4, out _));
                Assert.False(cache.Contains(loading, removed.LocalId));
                Assert.True(cache.TryGetMaterialOverride(loading, kept.LocalId, out var keptOverride));
                Assert.Equal(new byte[] { 7, 7 }, keptOverride);
                Assert.False(cache.TryGetMaterialOverride(loading, replaced.LocalId, out _));

                // The written file holds the merged region, not only the rows stored during the read.
                cache.Flush();
                using var reopened = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                Assert.True(reopened.TryGet(loading, kept.LocalId, 1, out _));
                Assert.True(reopened.TryGet(loading, replaced.LocalId, 20, out _));
                Assert.True(reopened.TryGet(loading, added.LocalId, 4, out _));
                Assert.False(reopened.Contains(loading, removed.LocalId));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void ARegionThatOnlyEverHadRowsStoredKeepsItsFileRowsWhenFlushed()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000130UL;
                var first = CreateSnapshot(handle) with { LocalId = 31 };
                var second = CreateSnapshot(handle) with { LocalId = 32 };
                using (var seed = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    seed.Store(handle, first.LocalId, crc: 1, first);
                }

                // No lookup ever asks for the file before the store and the flush.
                using (var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    cache.Store(handle, second.LocalId, crc: 2, second);
                    cache.Flush();
                }

                using var reopened = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                Assert.True(reopened.TryGet(handle, first.LocalId, 1, out _));
                Assert.True(reopened.TryGet(handle, second.LocalId, 2, out _));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        private static WorldObjectSnapshot CreateSnapshot(ulong regionHandle)
        {
            return new WorldObjectSnapshot(
                Guid.NewGuid(),
                regionHandle,
                17,
                0,
                new Vector3(10, 20, 30),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f),
                new Vector3(1.5f, 2.5f, 3.5f),
                ObjectFlags.Physics | ObjectFlags.CanModify,
                null)
            {
                Material = ObjectMaterial.Glass,
                Pcode = 9,
                GenericData = new byte[] { 1, 2, 3, 4 },
                Text = "Cached prim",
                TextColor = new byte[] { 255, 0, 0, 255 },
                Velocity = new Vector3(0.1f, 0.2f, 0.3f),
                Shape = new ObjectShapeParameters
                {
                    PathCurve = 0x10,
                    ProfileCurve = 1,
                    PathScaleX = 100,
                    PathScaleY = 100,
                },
                TextureEntry = new byte[] { 9, 8, 7, 6 },
                TextureAnimation = new byte[16],
                NameValues = new Dictionary<string, string> { ["hello"] = "world" },
                AttachmentState = 0,
                OwnerId = Guid.NewGuid(),
            };
        }

        private static string NewDirectory()
        {
            return Path.Combine(Path.GetTempPath(), "fopslop-object-cache-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        }

        private static void DeleteDirectory(string root)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
