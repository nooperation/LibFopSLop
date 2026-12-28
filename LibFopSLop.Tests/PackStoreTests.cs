using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class PackStoreTests : IDisposable
    {
        private const long Megabyte = 1024 * 1024;
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "fopslop-pack-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }

        [Fact]
        public void RecordsAreReadBackByIdAndKindAlsoAfterARestart()
        {
            var id = Guid.NewGuid();
            using (var store = new PackStore(_directory, 100 * Megabyte))
            {
                Assert.Null(store.Read(new PackKey(id, 1)));
                Assert.True(store.TryWrite(new PackKey(id, 1), [1, 2, 3]));
                Assert.True(store.TryWrite(new PackKey(id, 2), []));
                Assert.True(store.TryWriteParts(new PackKey(id, 3), [Bytes(100_000, 3)[..400], [], Bytes(100_000, 3)[400..]]));
                Assert.True(store.TryWrite(new PackKey(id, 1), [4, 5]));
                Assert.Equal([4, 5], store.Read(new PackKey(id, 1)));
                Assert.Equal(3, store.Count);
            }

            using var again = new PackStore(_directory, 100 * Megabyte);
            Assert.Equal([4, 5], again.Read(new PackKey(id, 1)));
            Assert.Equal([], again.Read(new PackKey(id, 2))!);
            Assert.Equal(Bytes(100_000, 3), again.Read(new PackKey(id, 3)));
            Assert.False(again.Contains(new PackKey(id, 4)));
            // The same file goes on
            Assert.True(again.TryWrite(new PackKey(id, 4), [9]));
            Assert.Equal([9], again.Read(new PackKey(id, 4)));
            Assert.Single(Directory.GetFiles(_directory));
        }

        [Fact]
        public void AStoreThatWasNotClosedIsWalkedUpToTheFirstBrokenRecord()
        {
            var keys = Enumerable.Range(0, 20).Select(static kind => new PackKey(Guid.NewGuid(), kind)).ToArray();
            string path;
            using (var store = new PackStore(_directory, 100 * Megabyte))
            {
                foreach (var key in keys)
                {
                    store.TryWrite(key, Bytes(1000, key.Kind));
                }

                // As a crash leaves it: no list, and the last record only in part
                path = Path.Combine(_directory, "copy");
                using var source = new FileStream(Directory.GetFiles(_directory).Single(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var target = File.Create(path);
                source.CopyTo(target);
                target.SetLength(target.Length - 200);
            }

            File.Delete(Directory.GetFiles(_directory, "*.pack").Single());
            File.Move(path, Path.Combine(_directory, "0000000000000001-00000000.pack"));
            for (var start = 0; start < 2; start++)
            {
                using var again = new PackStore(_directory, 100 * Megabyte);
                Assert.Equal(19 + start, again.Count);
                Assert.All(keys[..19], key => Assert.Equal(Bytes(1000, key.Kind), again.Read(key)));
                Assert.Equal(start == 1, again.Contains(keys[19]));
                again.TryWrite(keys[19], Bytes(1000, 19));
            }
        }

        [Fact]
        public void ARemovedRecordStaysAway()
        {
            var gone = new PackKey(Guid.NewGuid(), 1);
            var kept = new PackKey(gone.Id, 2);
            using (var store = new PackStore(_directory, 100 * Megabyte))
            {
                store.TryWrite(gone, [1]);
                store.TryWrite(kept, [2]);
                store.Remove(gone);
                store.Remove(new PackKey(Guid.NewGuid(), 1));
                Assert.Null(store.Read(gone));
            }

            using var again = new PackStore(_directory, 100 * Megabyte);
            Assert.False(again.Contains(gone));
            Assert.Equal([2], again.Read(kept));
            Assert.True(again.Clear() > 0);
            Assert.Null(again.Read(kept));
            Assert.Empty(Directory.GetFiles(_directory));
            Assert.True(again.TryWrite(kept, [3]));
            Assert.Equal([3], again.Read(kept));
        }

        [Fact]
        public void TheOldestSegmentsGoButNotWhatIsInUse()
        {
            using var store = new PackStore(_directory, 40 * Megabyte);
            var used = new PackKey(Guid.NewGuid(), -1);
            store.TryWrite(used, Bytes(5000, 7));
            var first = new PackKey(Guid.NewGuid(), 0);
            store.TryWrite(first, Bytes(5000, 8));
            for (var index = 0; index < 1500; index++)
            {
                store.TryWrite(new PackKey(Guid.NewGuid(), index), new byte[100_000]);
                Assert.Equal(Bytes(5000, 7), store.Read(used));
            }

            Assert.True(store.Bytes <= 40 * Megabyte, store.Bytes.ToString());
            Assert.True(store.Bytes > 30 * Megabyte, store.Bytes.ToString());
            Assert.False(store.Contains(first));
            Assert.InRange(store.Refreshed, 1, 20);
            Assert.Equal(store.Bytes, Directory.GetFiles(_directory).Sum(static path => new FileInfo(path).Length));

            store.SetLimit(10 * Megabyte);
            Assert.True(store.Bytes <= 10 * Megabyte);
            Assert.InRange(store.Count, 50, 110);
        }

        [Fact]
        public async Task ManyThreadsWriteAndReadAtOnce()
        {
            using (var store = new PackStore(_directory, 60 * Megabyte))
            {
                await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Run(() =>
                {
                    var random = new Random(thread);
                    var mine = new List<PackKey>();
                    for (var index = 0; index < 300; index++)
                    {
                        var key = new PackKey(Guid.NewGuid(), (thread * 1000) + index);
                        Assert.True(store.TryWrite(key, Bytes(random.Next(20_000), key.Kind)));
                        mine.Add(key);
                        var other = mine[random.Next(mine.Count)];
                        var read = store.Read(other);
                        Assert.NotNull(read);
                        Assert.Equal(Bytes(read.Length, other.Kind), read);
                    }
                })));
            }

            using var again = new PackStore(_directory, 60 * Megabyte);
            Assert.Equal(2400, again.Count);
            Assert.All(again.Keys(), key => Assert.NotNull(again.Read(key)));
        }

        [Fact]
        public void TwoStoresInOneFolderWriteToFilesOfTheirOwn()
        {
            var mine = new PackKey(Guid.NewGuid(), 1);
            var theirs = new PackKey(Guid.NewGuid(), 2);
            using (var one = new PackStore(_directory, 100 * Megabyte))
            {
                one.TryWrite(mine, [1]);
                using var two = new PackStore(_directory, 100 * Megabyte);
                Assert.Equal([1], two.Read(mine));
                Assert.True(two.TryWrite(theirs, [2]));
                Assert.True(one.TryWrite(mine, [3]));
                Assert.Equal([3], one.Read(mine));
                Assert.Equal([1], two.Read(mine));
                Assert.Equal(2, Directory.GetFiles(_directory).Length);
            }

            using var again = new PackStore(_directory, 100 * Megabyte);
            Assert.Equal([3], again.Read(mine));
            Assert.Equal([2], again.Read(theirs));
        }

        [Fact]
        public void ForeignAndDamagedFilesAreNoTrouble()
        {
            var key = new PackKey(Guid.NewGuid(), 1);
            Directory.CreateDirectory(_directory);
            File.WriteAllBytes(Path.Combine(_directory, "0.pack"), [1, 2, 3]);
            using (var store = new PackStore(_directory, 100 * Megabyte))
            {
                Assert.Equal(0, store.Count);
                store.TryWrite(key, Bytes(1000, 1));
                store.TryWrite(new PackKey(key.Id, 2), Bytes(1000, 2));
                store.TryWrite(new PackKey(key.Id, 3), Bytes(1001, 3));
            }

            var path = Directory.GetFiles(_directory).Single();
            var bytes = File.ReadAllBytes(path);
            // Its header, while the list at the end still names it
            bytes[16 + 5] ^= 0xFF;
            // and a byte in the middle of the last one
            bytes[bytes.AsSpan().IndexOf(Bytes(1001, 3)) + 500] ^= 1;
            File.WriteAllBytes(path, bytes);
            using var again = new PackStore(_directory, 100 * Megabyte);
            Assert.Null(again.Read(key));
            Assert.False(again.Contains(key));
            Assert.Null(again.Read(new PackKey(key.Id, 3)));
            Assert.Equal(Bytes(1000, 2), again.Read(new PackKey(key.Id, 2)));
        }

        private static byte[] Bytes(int length, int seed)
        {
            var bytes = new byte[length];
            for (var index = 0; index < length; index++)
            {
                bytes[index] = (byte)((index * 7) + seed);
            }

            return bytes;
        }
    }
}
