using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DecodedTextureDiskCacheTests
{
    [Fact]
    public async Task WritesAndReadsDecodedRgbaByDimension()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = new byte[4 * 4 * 4];
            for (var index = 0; index < rgba.Length; index++)
            {
                rgba[index] = (byte)(index * 17);
            }

            var source = new WorldTextureAsset(id, 4, 4, rgba, HasAlpha: true);
            await cache.WriteAsync(source, 1024, CancellationToken.None);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            Assert.NotNull(restored);
            Assert.Equal(id, restored.Id);
            Assert.Equal(4, restored.Width);
            Assert.Equal(4, restored.Height);
            Assert.True(restored.HasAlpha);
            Assert.Equal(rgba, restored.Rgba);

            // Low-quality tiers store their smaller copies under a separate key.
            Assert.Null(await cache.TryReadAsync(id, 512, CancellationToken.None));
        }
        finally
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

    [Fact]
    public async Task WritesAndReadsMipAndCompressedPayloads()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = new byte[8 * 8 * 4];
            for (var index = 0; index < rgba.Length; index++)
            {
                rgba[index] = (byte)(index * 7);
            }

            var mip = new byte[4 * 4 * 4];
            mip[0] = 9;
            var compressedLevels = new List<byte[]> { new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, new byte[] { 9, 10, 11, 12, 13, 14, 15, 16 } };
            var source = new WorldTextureAsset(id, 8, 8, rgba, HasAlpha: false)
            {
                MipLevels = [mip],
                Compressed = new WorldCompressedTexture(WorldTextureCompression.Bc1, 8, 8, compressedLevels),
            };
            await cache.WriteAsync(source, 1024, CancellationToken.None);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            Assert.NotNull(restored);
            Assert.Equal(rgba, restored.Rgba);
            Assert.NotNull(restored.MipLevels);
            Assert.Equal(mip, Assert.Single(restored.MipLevels));
            Assert.NotNull(restored.Compressed);
            Assert.Equal(WorldTextureCompression.Bc1, restored.Compressed.Format);
            Assert.Equal(2, restored.Compressed.Levels.Count);
            Assert.Equal(compressedLevels[0], restored.Compressed.Levels[0]);
            Assert.Equal(compressedLevels[1], restored.Compressed.Levels[1]);
        }
        finally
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

    [Fact]
    public async Task ReadsVersionOneRgbaEntries()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var directory = Path.Combine(root, "decoded-textures-v1");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"{id:N}-1024.rgba");
            var rgba = new byte[4 * 4 * 4];
            for (var index = 0; index < rgba.Length; index++)
            {
                rgba[index] = (byte)(index + 1);
            }

            var header = new byte[24];
            "LFTEX001"u8.CopyTo(header);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 4);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 4);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 0);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), rgba.Length);
            await File.WriteAllBytesAsync(path, [.. header, .. rgba]);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            Assert.NotNull(restored);
            Assert.Equal(rgba, restored.Rgba);
            Assert.Null(restored.MipLevels);
            Assert.Null(restored.Compressed);
        }
        finally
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

    [Fact]
    public async Task RejectsVersionTwoEntriesWrittenByTheBrokenConversion()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var directory = Path.Combine(root, "decoded-textures-v1");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"{id:N}-1024.rgba");
            var rgbaLength = 4 * 4 * 4;
            var header = new byte[32];
            "LFTEX002"u8.CopyTo(header);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 4);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 4);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), rgbaLength);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), 0);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), 0);
            await File.WriteAllBytesAsync(path, [.. header, .. new byte[rgbaLength]]);

            // Version 2 wrote all-zero RGBA after the InstallPixels regression; those entries must never
            // reach the renderer again, so an unknown magic is a miss and the texture is decoded fresh.
            Assert.Null(await cache.TryReadAsync(id, 1024, CancellationToken.None));
        }
        finally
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

    [Fact]
    public async Task IgnoresMissingOrForeignEntries()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);

            Assert.Null(await cache.TryReadAsync(Guid.NewGuid(), 1024, CancellationToken.None));

            var directory = Path.Combine(root, "decoded-textures-v1");
            Directory.CreateDirectory(directory);
            var id = Guid.NewGuid();
            var path = Path.Combine(directory, $"{id:N}-1024.rgba");
            await File.WriteAllBytesAsync(path, "not a texture"u8.ToArray());

            Assert.Null(await cache.TryReadAsync(id, 1024, CancellationToken.None));
        }
        finally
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
