using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class SculptMapDiskCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "libfopslop-sculpt-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static WorldSculptMap Map(int width, int height, byte type)
    {
        var pixels = new byte[width * height * 4];
        new Random(width + height).NextBytes(pixels);
        return new WorldSculptMap(pixels, width, height, type);
    }

    [Fact]
    public void AMapComesBackAsItWasWithTheKindOfThePrimThatAsks()
    {
        var id = Guid.NewGuid();
        var map = Map(64, 32, 1);
        using (var writer = new SculptMapDiskCache(_directory))
        {
            writer.Write(id, map);
        }

        // Another session: the index comes from the folder
        using var cache = new SculptMapDiskCache(_directory);
        var read = cache.TryRead(id, 0x81)!;
        Assert.Equal((64, 32, (byte)0x81), (read.Width, read.Height, read.SculptType));
        Assert.Equal(map.Rgba, read.Rgba);
        Assert.Equal(1, cache.Hits);
        Assert.Null(cache.TryRead(Guid.NewGuid(), 1));
        Assert.InRange(cache.Measure(), map.Rgba.Length + 16, map.Rgba.Length + 200);

        Assert.Equal(cache.Measure(), cache.Clear());
        Assert.Null(cache.TryRead(id, 1));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(16)]
    [InlineData(1000)]
    [InlineData(4112)]
    public void AFileOfTheOldLayoutIsTakenOverUnlessItIsDamaged(int length)
    {
        var id = Guid.NewGuid();
        var map = Map(32, 32, 1);
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, id.ToString("N") + ".sculptmap");
        byte[] whole = [.. "LFSCM001"u8, 32, 0, 0, 0, 32, 0, 0, 0, .. map.Rgba];
        File.WriteAllBytes(path, whole.AsSpan(0, length).ToArray());

        using var cache = new SculptMapDiskCache(_directory);
        Assert.Equal(length == whole.Length ? map.Rgba : null, cache.TryRead(id, 1)?.Rgba);
        Assert.False(File.Exists(path));
        cache.Write(id, map);
        Assert.Equal(map.Rgba, cache.TryRead(id, 1)!.Rgba);
    }

    [Fact]
    public void AHugeMapAndAWrongSizeAreNotKept()
    {
        using var cache = new SculptMapDiskCache(_directory);
        cache.Write(Guid.NewGuid(), Map(1024, 512, 1));
        cache.Write(Guid.NewGuid(), new WorldSculptMap(new byte[12], 64, 64, 1));
        Assert.Equal(0, cache.Writes);
        Assert.False(Directory.Exists(_directory));
    }
}
