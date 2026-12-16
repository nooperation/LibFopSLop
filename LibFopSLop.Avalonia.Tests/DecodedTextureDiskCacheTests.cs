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
    public async Task CompressedEntriesKeepBaseRgbaButDropRgbaMips()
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

            var path = Path.Combine(root, "decoded-textures-v1", $"{id:N}-1024.rgba");
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal("LFTEX004"u8.ToArray(), bytes[..8]);
            // Header (36) + RGBA (256) + two length-prefixed compressed levels; no RGBA mip block.
            Assert.Equal(36 + rgba.Length + 2 * (4 + 8), bytes.Length);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            Assert.NotNull(restored);
            Assert.Equal(rgba, restored.Rgba);
            Assert.False(restored.HasAlpha);
            // The BC upload ignores RGBA mips; the texture service rebuilds them only without BC support.
            Assert.Null(restored.MipLevels);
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
    public async Task CompressedNonPowerOfTwoEntriesRoundTripSingleLevel()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = new byte[12 * 4 * 4];
            rgba[3] = 128;
            var level = new byte[3 * 16];
            level[0] = 42;
            var source = new WorldTextureAsset(id, 12, 4, rgba, HasAlpha: true)
            {
                Compressed = new WorldCompressedTexture(WorldTextureCompression.Bc3, 12, 4, [level]),
            };
            await cache.WriteAsync(source, 1024, CancellationToken.None);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            Assert.NotNull(restored);
            Assert.True(restored.HasAlpha);
            Assert.Equal(rgba, restored.Rgba);
            Assert.Null(restored.MipLevels);
            Assert.NotNull(restored.Compressed);
            Assert.Equal(WorldTextureCompression.Bc3, restored.Compressed.Format);
            Assert.Equal(level, Assert.Single(restored.Compressed.Levels));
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
    public async Task UncompressedEntriesKeepRgbaMips()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = new byte[4 * 4 * 4];
            for (var index = 0; index < rgba.Length; index++)
            {
                rgba[index] = (byte)(index * 3);
            }

            var mip1 = new byte[2 * 2 * 4];
            mip1[0] = 5;
            var mip2 = new byte[1 * 1 * 4];
            mip2[0] = 6;
            var source = new WorldTextureAsset(id, 4, 4, rgba, HasAlpha: false)
            {
                MipLevels = [mip1, mip2],
            };
            await cache.WriteAsync(source, 1024, CancellationToken.None);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            Assert.NotNull(restored);
            Assert.Equal(rgba, restored.Rgba);
            Assert.Null(restored.Compressed);
            Assert.NotNull(restored.MipLevels);
            Assert.Equal(2, restored.MipLevels.Count);
            Assert.Equal(mip1, restored.MipLevels[0]);
            Assert.Equal(mip2, restored.MipLevels[1]);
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
    public async Task ReadsVersionThreeEntriesAndRewritesThemWithoutRgbaMips()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var directory = Path.Combine(root, "decoded-textures-v1");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"{id:N}-1024.rgba");
            var rgba = new byte[2 * 2 * 4];
            for (var index = 0; index < rgba.Length; index++)
            {
                rgba[index] = (byte)(index + 1);
            }

            var mip = new byte[] { 7, 7, 7, 7 };
            byte[] level0 = [1, 2, 3, 4, 5, 6, 7, 8];
            byte[] level1 = [9, 10, 11, 12, 13, 14, 15, 16];
            var header = new byte[32];
            "LFTEX003"u8.CopyTo(header);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 0);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), rgba.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), (int)WorldTextureCompression.Bc1);
            await File.WriteAllBytesAsync(path, [.. header, .. rgba, .. Block(mip), .. Block(level0), .. Block(level1)]);

            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);

            // The legacy read returns exactly what version 3 stored.
            Assert.NotNull(restored);
            Assert.Equal(rgba, restored.Rgba);
            Assert.NotNull(restored.MipLevels);
            Assert.Equal(mip, Assert.Single(restored.MipLevels));
            Assert.NotNull(restored.Compressed);
            Assert.Equal(2, restored.Compressed.Levels.Count);

            // ...and migrates the entry to version 4 without the RGBA mip block.
            var rewritten = await File.ReadAllBytesAsync(path);
            Assert.Equal("LFTEX004"u8.ToArray(), rewritten[..8]);
            Assert.Equal(36 + rgba.Length + 2 * (4 + 8), rewritten.Length);

            var reread = await cache.TryReadAsync(id, 1024, CancellationToken.None);
            Assert.NotNull(reread);
            Assert.Equal(rgba, reread.Rgba);
            Assert.Null(reread.MipLevels);
            Assert.NotNull(reread.Compressed);
            Assert.Equal(level0, reread.Compressed.Levels[0]);
            Assert.Equal(level1, reread.Compressed.Levels[1]);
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

        static byte[] Block(byte[] payload)
        {
            var block = new byte[4 + payload.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(block, payload.Length);
            payload.CopyTo(block, 4);
            return block;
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
