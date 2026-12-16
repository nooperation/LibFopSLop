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
