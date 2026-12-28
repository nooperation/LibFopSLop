using System.Text;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MeshBlockDiskCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fopslop-mesh-blocks-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void RoundTripsHeaderAndFetchedBlocks()
    {
        var assetId = Guid.NewGuid();
        var header = new byte[] { 1, 2, 3, 4 };
        using (var cache = new MeshBlockDiskCache(_directory))
        {
            cache.Write(assetId, new SecondLifeMeshBlockSet(header, new Dictionary<string, byte[]> { ["high_lod"] = [10, 20, 30], ["skin"] = [40, 50] }));
            // A block that comes later joins the others
            cache.Write(assetId, new SecondLifeMeshBlockSet(header, new Dictionary<string, byte[]> { ["low_lod"] = [60], ["unknown"] = [70] }));
        }

        using var again = new MeshBlockDiskCache(_directory);
        var read = again.TryRead(assetId);
        Assert.NotNull(read);
        Assert.Equal(header, read.Header);
        Assert.Equal(["high_lod", "low_lod", "skin"], read.Blocks.Keys.Order());
        Assert.Equal([10, 20, 30], read.Blocks["high_lod"]);
        Assert.Equal([60], read.Blocks["low_lod"]);
        Assert.Equal([40, 50], read.Blocks["skin"]);
        Assert.Equal(header, again.TryReadHeader(assetId));
        Assert.Null(again.TryRead(Guid.NewGuid()));
        Assert.Equal(again.Measure(), again.Clear());
        Assert.Null(again.TryRead(assetId));
    }

    [Fact]
    public void WithoutAHeaderNothingIsKept()
    {
        using var cache = new MeshBlockDiskCache(_directory);
        var assetId = Guid.NewGuid();
        cache.Write(assetId, new SecondLifeMeshBlockSet([], new Dictionary<string, byte[]> { ["skin"] = [1] }));
        Assert.Null(cache.TryRead(assetId));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task ConcurrentLevelsOfDetailOfOneMeshAreAllKept()
    {
        using var cache = new MeshBlockDiskCache(_directory);
        string[] names = ["lowest_lod", "low_lod", "medium_lod", "high_lod"];
        for (var round = 0; round < 20; round++)
        {
            var assetId = Guid.NewGuid();
            await Task.WhenAll(names.Select((name, index) => Task.Run(() => cache.Write(
                assetId,
                new SecondLifeMeshBlockSet([1, 2, 3], new Dictionary<string, byte[]> { [name] = [(byte)index] })))));

            var read = cache.TryRead(assetId);
            Assert.NotNull(read);
            Assert.Equal(names.Order(), read.Blocks.Keys.Order());
        }
    }

    [Fact]
    public async Task AFileOfTheOldLayoutMovesIntoTheStoreWhenItIsRead()
    {
        var used = WriteOldFile([1, 2, 3, 4], ("high_lod", [5, 6]), ("skin", [7]));
        var unused = WriteOldFile([1, 2], ("low_lod", [8]));
        var damaged = WriteOldFile([1, 2], ("low_lod", [8]));
        File.WriteAllBytes(OldPath(damaged), [.. File.ReadAllBytes(OldPath(damaged))[..18], 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        using (var cache = new MeshBlockDiskCache(_directory))
        {
            var reads = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => cache.TryRead(used))));
            Assert.All(reads, read => Assert.Equal([5, 6], read!.Blocks["high_lod"]));
            Assert.Null(cache.TryRead(damaged));
            Assert.False(File.Exists(OldPath(used)));
            Assert.False(File.Exists(OldPath(damaged)));
            Assert.True(File.Exists(OldPath(unused)));
        }

        using var again = new MeshBlockDiskCache(_directory);
        Assert.Equal([7], again.TryRead(used)!.Blocks["skin"]);
        // One that is written to keeps what its file had
        again.Write(unused, new SecondLifeMeshBlockSet([1, 2], new Dictionary<string, byte[]> { ["high_lod"] = [9] }));
        Assert.Equal(["high_lod", "low_lod"], again.TryRead(unused)!.Blocks.Keys.Order());
        Assert.Empty(Directory.GetFiles(_directory, "*.meshblocks"));
    }

    [Fact]
    public void TheOldestFilesOfTheOldLayoutGoWhenTheyDoNotFit()
    {
        var older = WriteOldFile([1], ("low_lod", new byte[3000]));
        var newer = WriteOldFile([1], ("low_lod", new byte[3000]));
        File.SetLastWriteTimeUtc(OldPath(older), DateTime.UtcNow - TimeSpan.FromDays(3));
        using var cache = new MeshBlockDiskCache(_directory, maximumBytes: 5000);
        cache.Write(Guid.NewGuid(), new SecondLifeMeshBlockSet([1], new Dictionary<string, byte[]> { ["low_lod"] = [1] }));
        Assert.False(File.Exists(OldPath(older)));
        Assert.Null(cache.TryRead(older));
        Assert.NotNull(cache.TryRead(newer));
    }

    private string OldPath(Guid assetId) => Path.Combine(_directory, assetId.ToString("N") + ".meshblocks");

    private Guid WriteOldFile(byte[] header, params (string Name, byte[] Data)[] blocks)
    {
        var assetId = Guid.NewGuid();
        Directory.CreateDirectory(_directory);
        using var writer = new BinaryWriter(File.Create(OldPath(assetId)), Encoding.UTF8);
        writer.Write("LFMB1\0\0\0"u8);
        writer.Write(header.Length);
        writer.Write(header);
        writer.Write(blocks.Length);
        foreach (var (name, data) in blocks)
        {
            writer.Write(name);
            writer.Write(data.Length);
            writer.Write(data);
        }

        return assetId;
    }
}
