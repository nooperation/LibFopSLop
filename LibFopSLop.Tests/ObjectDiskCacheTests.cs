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
                var path = Path.Combine(root, $"{handle:X16}.objects");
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
                var path = Path.Combine(root, $"{handle:X16}.objects");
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

        [Fact]
        public void AReleasedRegionLeavesMemoryOnceItIsSavedAndIsReadAgainWhenUsed()
        {
            var root = NewDirectory();
            try
            {
                var left = 0x000003E800000131UL;
                var current = 0x000003E800000132UL;
                var id = Guid.NewGuid();
                var first = CreateSnapshot(left) with { LocalId = 41 };
                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                Assert.False(cache.HasEntries(left, id));
                cache.Store(left, first.LocalId, crc: 1, first);
                cache.StoreMaterialOverride(left, first.LocalId, [5]);
                cache.Store(current, 42, crc: 2, CreateSnapshot(current) with { LocalId = 42 });
                cache.Release(left);

                // Not saved yet
                Assert.Equal(0, cache.DropReleased(TimeSpan.Zero));
                cache.Flush();
                Assert.Equal(0, cache.DropReleased(TimeSpan.FromHours(1)));
                Assert.Equal((2, 2), cache.InMemory);
                Assert.Equal(1, cache.DropReleased(TimeSpan.Zero));
                Assert.Equal((1, 1), cache.InMemory);

                Assert.True(cache.HasEntries(left, id));
                Assert.True(cache.TryGet(left, first.LocalId, 1, out var stored));
                Assert.Equal(first.Id, stored.Id);
                Assert.True(cache.TryGetMaterialOverride(left, first.LocalId, out _));

                // Used since the release: it stays
                Assert.Equal(0, cache.DropReleased(TimeSpan.Zero));
                Assert.Equal((2, 2), cache.InMemory);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void WithOnlyAnIndexSavedRowsGiveUpTheirObjectsAndGetThemBackWhenAskedFor()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000141UL;
                var id = Guid.NewGuid();
                var first = CreateSnapshot(handle) with { LocalId = 61 };
                var second = CreateSnapshot(handle) with { LocalId = 62 };
                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                Assert.False(cache.HasEntries(handle, id));
                cache.Store(handle, first.LocalId, crc: 1, first);
                cache.Store(handle, second.LocalId, crc: 2, second);

                // With the world shown nothing is taken
                Assert.Equal(0, cache.Slim(TimeSpan.Zero));
                cache.KeepsIndexOnly = true;
                // Not in the file yet
                Assert.Equal(0, cache.Slim(TimeSpan.Zero));
                cache.Flush();
                Assert.Equal(0, cache.Slim(TimeSpan.FromHours(1)));
                Assert.Equal(2, cache.Slim(TimeSpan.Zero));
                Assert.Equal((1, 2), cache.InMemory);
                Assert.Equal(0, cache.RowsWithObjects);
                Assert.True(cache.Contains(handle, first.LocalId));

                // A different version is not in the cache, and needs no file
                Assert.False(cache.TryGet(handle, first.LocalId, 9, out _));
                Assert.Equal(0, cache.RowsWithObjects);
                Assert.True(cache.TryGet(handle, first.LocalId, 1, out var stored));
                Assert.Equal(first.Id, stored.Id);
                Assert.Equal(2, cache.RowsWithObjects);
                Assert.True(cache.TryGet(handle, second.LocalId, 2, out stored));
                Assert.Equal(second.Id, stored.Id);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void WithOnlyAnIndexAChangedRowIsWrittenWithTheOnesThatAreInTheFileOnly()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000142UL;
                var id = Guid.NewGuid();
                var kept = CreateSnapshot(handle) with { LocalId = 71 };
                var changed = CreateSnapshot(handle) with { LocalId = 72 };
                var added = CreateSnapshot(handle) with { LocalId = 73 };
                var options = new ObjectCacheOptions { Directory = root, KeepsIndexOnly = true };
                using (var cache = new ObjectDiskCache(options))
                {
                    Assert.False(cache.HasEntries(handle, id));
                    cache.Store(handle, kept.LocalId, crc: 1, kept);
                    cache.Store(handle, changed.LocalId, crc: 2, changed);
                    cache.StoreMaterialOverride(handle, kept.LocalId, [5]);
                    cache.Flush();
                    Assert.Equal(2, cache.Slim(TimeSpan.Zero));

                    // The same again changes nothing, a new version and a new object keep theirs until they are written
                    cache.Store(handle, kept.LocalId, crc: 1, kept);
                    cache.Store(handle, changed.LocalId, crc: 3, changed with { Text = "changed" });
                    cache.Store(handle, added.LocalId, crc: 4, added);
                    Assert.Equal(0, cache.Slim(TimeSpan.Zero));
                    Assert.Equal(2, cache.RowsWithObjects);
                    cache.Flush();
                    Assert.Equal(3, cache.Slim(TimeSpan.Zero));
                    Assert.Equal(0, cache.RowsWithObjects);
                }

                using var again = new ObjectDiskCache(options);
                Assert.True(again.HasEntries(handle, id));
                Assert.True(again.TryGet(handle, kept.LocalId, 1, out var stored));
                Assert.Equal(kept.Id, stored.Id);
                Assert.True(again.TryGetMaterialOverride(handle, kept.LocalId, out _));
                Assert.False(again.TryGet(handle, changed.LocalId, 2, out _));
                Assert.True(again.TryGet(handle, changed.LocalId, 3, out stored));
                Assert.Equal("changed", stored.Text);
                Assert.True(again.TryGet(handle, added.LocalId, 4, out stored));
                Assert.Equal(added.Id, stored.Id);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void WithOnlyAnIndexARowWhoseFileIsGoneIsNotInTheCache()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000143UL;
                var id = Guid.NewGuid();
                var first = CreateSnapshot(handle) with { LocalId = 81 };
                var later = CreateSnapshot(handle) with { LocalId = 82 };
                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root, KeepsIndexOnly = true });
                Assert.False(cache.HasEntries(handle, id));
                cache.Store(handle, first.LocalId, crc: 1, first);
                cache.Flush();
                Assert.Equal(1, cache.Slim(TimeSpan.Zero));
                foreach (var file in Directory.GetFiles(root))
                {
                    File.Delete(file);
                }

                Assert.False(cache.TryGet(handle, first.LocalId, 1, out _));
                Assert.False(cache.Contains(handle, first.LocalId));

                // What comes after that is kept as ever
                cache.Store(handle, later.LocalId, crc: 2, later);
                cache.Flush();
                Assert.Equal(1, cache.Slim(TimeSpan.Zero));
                Assert.True(cache.TryGet(handle, later.LocalId, 2, out var stored));
                Assert.Equal(later.Id, stored.Id);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void ARegionThatWasDroppedKeepsTheCacheIdOfThisSession()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000133UL;
                var id = Guid.NewGuid();
                var snapshot = CreateSnapshot(handle) with { LocalId = 51 };
                using (var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root }))
                {
                    // Nothing to save, so no file knows the id
                    Assert.False(cache.HasEntries(handle, id));
                    cache.Release(handle);
                    Assert.Equal(1, cache.DropReleased(TimeSpan.Zero));
                    cache.Store(handle, snapshot.LocalId, crc: 1, snapshot);
                }

                using var reopened = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                Assert.True(reopened.HasEntries(handle, id));
                Assert.True(reopened.TryGet(handle, snapshot.LocalId, 1, out _));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        private static ObjectCacheFile.Row Row(uint localId, int seen, uint parent = 0, Guid id = default, Guid item = default, ObjectFlags flags = 0)
        {
            var snapshot = CreateSnapshot(1) with
            {
                Id = id == Guid.Empty ? Guid.NewGuid() : id,
                LocalId = localId,
                ParentLocalId = parent,
                AttachmentItemId = item,
                Flags = flags,
            };
            return new ObjectCacheFile.Row { LocalId = localId, Crc = 1, Seen = seen, Snapshot = snapshot };
        }

        private static uint[] Usable(params ObjectCacheFile.Row[] rows)
        {
            return [.. ObjectDiskCache.SelectUsable(rows, 1000, static _ => false).Select(static row => row.LocalId).Order()];
        }

        [Fact]
        public void AFileLosesRowsThatCannotBeUsedAnyMore()
        {
            var moved = Guid.NewGuid();
            Assert.Equal([1u, 2, 6, 10], Usable(
                Row(1, 1000),
                Row(2, 990, parent: 1),
                // Not named by a simulator for too long
                Row(3, 1000 - ObjectDiskCache.KeptDays - 1),
                // The parent is gone, and with it the row that hangs on this one
                Row(4, 1000, parent: 99),
                Row(5, 1000, parent: 4),
                // The same object under the local id from before a restart
                Row(6, 1000, id: moved),
                Row(7, 995, id: moved),
                Row(8, 1000, item: Guid.NewGuid()),
                Row(9, 1000, flags: ObjectFlags.Temporary),
                // From before days were recorded
                Row(10, 0)));
        }

        [Fact]
        public void OfTooManyRowsThoseSeenLastStay()
        {
            var rows = Enumerable.Range(1, ObjectDiskCache.MostRows + 5).Select(static index => Row((uint)index, index <= 5 ? 980 : 1000)).ToArray();
            var usable = Usable(rows);
            Assert.Equal(ObjectDiskCache.MostRows, usable.Length);
            Assert.Equal(6u, usable[0]);
        }

        [Fact]
        public void AHitKeepsARowForAnotherMonth()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000134UL;
                var used = CreateSnapshot(handle) with { LocalId = 61 };
                var forgotten = CreateSnapshot(handle) with { LocalId = 62 };
                var options = new ObjectCacheOptions { Directory = root };
                using (var first = new ObjectDiskCache(options) { Today = static () => 1000 })
                {
                    first.Store(handle, 61, crc: 1, used);
                    first.Store(handle, 62, crc: 1, forgotten);
                }

                using (var second = new ObjectDiskCache(options) { Today = static () => 1020 })
                {
                    Assert.True(second.TryGet(handle, 61, 1, out _));
                }

                using var third = new ObjectDiskCache(options) { Today = static () => 1040 };
                Assert.True(third.TryGet(handle, 61, 1, out _));
                Assert.False(third.TryGet(handle, 62, 1, out _));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void WornAndTemporaryObjectsAreNotStoredAndReplaceAnOlderRow()
        {
            var root = NewDirectory();
            try
            {
                var handle = 0x000003E800000135UL;
                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                var snapshot = CreateSnapshot(handle) with { LocalId = 71 };
                cache.Store(handle, 71, crc: 1, snapshot);
                cache.Store(handle, 71, crc: 2, snapshot with { AttachmentItemId = Guid.NewGuid() });
                cache.Store(handle, 72, crc: 1, snapshot with { LocalId = 72, Flags = ObjectFlags.Temporary });
                Assert.False(cache.HasEntries(handle));
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void AbandonedTemporaryFilesAreDeletedButNotOneBeingWritten()
        {
            var root = NewDirectory();
            try
            {
                Directory.CreateDirectory(root);
                var handle = 0x000003E800000136UL;
                var abandoned = Path.Combine(root, "0000000000000001.objects.gz.aa.tmp");
                var current = Path.Combine(root, "0000000000000001.objects.bb.tmp");
                File.WriteAllText(abandoned, "x");
                File.WriteAllText(current, "x");
                File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-2));
                using var cache = new ObjectDiskCache(new ObjectCacheOptions { Directory = root });
                cache.Store(handle, 17, crc: 1, CreateSnapshot(handle) with { LocalId = 17 });
                cache.Flush();
                Assert.False(File.Exists(abandoned));
                Assert.True(File.Exists(current));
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
