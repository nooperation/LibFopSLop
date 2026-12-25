using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

[Collection(TextureCompressionSupportCollection.Name)]
public sealed class DecodedTextureDiskCacheTests
{
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef-1024.rgba", true)]
    [InlineData("0123456789abcdef0123456789abcdef-256-preview.rgba", true)]
    [InlineData("0123456789abcdef0123456789abcdef-512-bake.rgba", false)]
    [InlineData("0123456789abcdef0123456789abcdef-1024.rgba.0f.tmp", false)]
    [InlineData("not-a-texture.rgba", false)]
    public void IndexNamesAreWorldEntries(string fileName, bool indexed)
    {
        Assert.Equal(indexed, DecodedTextureDiskCache.TryParseIndexName(fileName, out var assetId));
        Assert.Equal(indexed ? Guid.Parse("0123456789abcdef0123456789abcdef") : Guid.Empty, assetId);
    }

    [Fact]
    public void IndexBitsSeparateDimensionsAndPreviews()
    {
        Assert.True(DecodedTextureDiskCache.TryParseIndexName("0123456789abcdef0123456789abcdef-256-preview.rgba", out _, out var bit));
        Assert.Equal(DecodedTextureDiskCache.IndexBit(256, preview: true), bit);
        Assert.NotEqual(DecodedTextureDiskCache.IndexBit(256, preview: false), bit);
        Assert.Equal(1, DecodedTextureDiskCache.IndexBit(128, preview: false));
        Assert.Equal(1 << 11, DecodedTextureDiskCache.IndexBit(4096, preview: true));
        Assert.Equal(0, DecodedTextureDiskCache.IndexBit(384, preview: false));
    }

    [Fact]
    public async Task ARemovedTextureIsGoneInEverySize_AndTheOthersStay()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var (id, other) = (Guid.NewGuid(), Guid.NewGuid());
            await cache.WriteAsync(new WorldTextureAsset(id, 8, 8, new byte[8 * 8 * 4], HasAlpha: false), 256, CancellationToken.None);
            await cache.WriteAsync(new WorldTextureAsset(id, 8, 8, new byte[8 * 8 * 4], HasAlpha: false), 512, CancellationToken.None);
            await cache.WriteAsync(new WorldTextureAsset(other, 8, 8, new byte[8 * 8 * 4], HasAlpha: false), 256, CancellationToken.None);

            cache.Remove(id);

            Assert.False(cache.MayContain(id));
            Assert.Empty(cache.ListEntries(id));
            Assert.Null(await cache.TryReadAsync(id, 256, CancellationToken.None));
            Assert.NotNull(await cache.TryReadAsync(other, 256, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TheIndexSkipsReadsOfDimensionsThatWereNeverWritten()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var writer = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = Enumerable.Range(0, 8 * 8 * 4).Select(index => (byte)index).ToArray();
            await writer.WriteAsync(new WorldTextureAsset(id, 8, 8, rgba, HasAlpha: false), 256, CancellationToken.None);

            // A new instance indexes the directory; its 256 entry reads, other dimensions are known absent.
            var cache = new DecodedTextureDiskCache(root);
            for (var wait = 0; wait < 200 && cache.MightHave(Guid.NewGuid(), 256, preview: false); wait++)
            {
                await Task.Delay(10);
            }

            Assert.True(cache.MayContain(id));
            Assert.True(cache.MightHave(id, 256, preview: false));
            Assert.False(cache.MightHave(id, 512, preview: false));
            Assert.False(cache.MightHave(id, 256, preview: true));
            Assert.NotNull(await cache.TryReadAsync(id, 256, CancellationToken.None));
            Assert.Null(await cache.TryReadAsync(id, 512, CancellationToken.None));

            // Its own writes update the index.
            await cache.WriteAsync(new WorldTextureAsset(id, 8, 8, rgba, HasAlpha: false), 512, CancellationToken.None);
            Assert.True(cache.MightHave(id, 512, preview: false));
            Assert.NotNull(await cache.TryReadAsync(id, 512, CancellationToken.None));
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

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
    public async Task WritesLeaveNoTemporaryFilesAndCorruptOrLockedEntriesAreHandled()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = Enumerable.Range(0, 8 * 8 * 4).Select(index => (byte)index).ToArray();
            await cache.WriteAsync(new WorldTextureAsset(id, 8, 8, rgba, HasAlpha: false), 1024, CancellationToken.None);

            // No temporary files are left behind, and the entry reads back.
            var file = Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
            Assert.NotNull(await cache.TryReadAsync(id, 1024, CancellationToken.None));

            // An entry with a damaged header reads as a miss.
            var bytes = await File.ReadAllBytesAsync(file);
            Array.Clear(bytes, 0, 8);
            await File.WriteAllBytesAsync(file, bytes);
            Assert.Null(await cache.TryReadAsync(id, 1024, CancellationToken.None));

            // While another handle locks the entry, a write is skipped (its temporary file removed), not failed.
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await cache.WriteAsync(new WorldTextureAsset(id, 8, 8, rgba, HasAlpha: false), 1024, CancellationToken.None);
            }

            Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories));

            // Rewriting replaces the damaged entry.
            await cache.WriteAsync(new WorldTextureAsset(id, 8, 8, rgba, HasAlpha: false), 1024, CancellationToken.None);
            var restored = await cache.TryReadAsync(id, 1024, CancellationToken.None);
            Assert.NotNull(restored);
            Assert.Equal(rgba, restored.Rgba);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task SlimEntriesKeepTheChainVerdictAndPickMaskAndMissForPixelReaders()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        var previous = WorldTextureCompressionSupport.BcAvailable;
        WorldTextureCompressionSupport.BcAvailable = true;
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            const int size = 64;
            var rgba = new byte[size * size * 4];
            for (var texel = 0; texel < size * size; texel++)
            {
                rgba[texel * 4] = (byte)texel;
                rgba[texel * 4 + 1] = 90;
                rgba[texel * 4 + 2] = 200;
                rgba[texel * 4 + 3] = (byte)(texel % 5 == 0 ? 0 : 255);
            }

            var id = Guid.NewGuid();
            var asset = new WorldTextureAsset(id, size, size, rgba, HasAlpha: true)
            {
                Compressed = WorldTextureCompressor.Compress(size, size, rgba, hasAlpha: true, mipLevels: null),
            };
            await cache.WriteAsync(asset, 1024, CancellationToken.None, keepPixels: false);
            var slimBytes = new FileInfo(Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories))).Length;

            var uploadOnly = await cache.TryReadAsync(id, 1024, CancellationToken.None, pixelsRequired: false);
            Assert.NotNull(uploadOnly);
            Assert.Empty(uploadOnly.Rgba);
            Assert.True(uploadOnly.HasAlpha);
            Assert.Equal(asset.IsAlphaMask, uploadOnly.IsAlphaMask);
            Assert.Equal(WorldTextureAsset.BuildPickAlphaMask(size, size, rgba), uploadOnly.PickAlphaMask);
            Assert.Equal(asset.Compressed!.Levels, uploadOnly.Compressed!.Levels);

            // Pixel readers, and hosts whose context reported no S3TC, decode the asset instead. Before a context has
            // reported (login, World view not open yet) or after it is lost, a BC host still reads the slim entry.
            Assert.Null(await cache.TryReadAsync(id, 1024, CancellationToken.None));
            WorldTextureCompressionSupport.ContextLost();
            Assert.NotNull(await cache.TryReadAsync(id, 1024, CancellationToken.None, pixelsRequired: false));
            WorldTextureCompressionSupport.Configure(new WorldTextureCompressionCapabilities(false, false, false, false));
            Assert.Null(await cache.TryReadAsync(id, 1024, CancellationToken.None, pixelsRequired: false));
            WorldTextureCompressionSupport.Configure(new WorldTextureCompressionCapabilities(true, false, false, false));

            // The full entry a pixel reader writes replaces it and is several times larger.
            await cache.WriteAsync(asset, 1024, CancellationToken.None);
            var fullBytes = new FileInfo(Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories))).Length;
            Assert.True(fullBytes > slimBytes * 3, $"{fullBytes} vs {slimBytes}");
            Assert.Equal(rgba, (await cache.TryReadAsync(id, 1024, CancellationToken.None))!.Rgba);
        }
        finally
        {
            WorldTextureCompressionSupport.BcAvailable = previous;
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task UploadOnlyReadsKeepTheChainVerdictAndPickMaskWithoutRgba()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        var previous = WorldTextureCompressionSupport.BcAvailable;
        WorldTextureCompressionSupport.BcAvailable = true;
        try
        {
            var cache = new DecodedTextureDiskCache(root);
            const int size = 8;
            var rgba = new byte[size * size * 4];
            for (var texel = 0; texel < size * size; texel++)
            {
                rgba[texel * 4] = (byte)(texel * 3);
                rgba[texel * 4 + 1] = 90;
                rgba[texel * 4 + 2] = 200;
                rgba[texel * 4 + 3] = (byte)(texel % 3 == 0 ? 0 : 255);
            }

            var alphaId = Guid.NewGuid();
            var alpha = new WorldTextureAsset(alphaId, size, size, rgba, HasAlpha: true)
            {
                Compressed = WorldTextureCompressor.Compress(size, size, rgba, hasAlpha: true, mipLevels: null),
            };
            await cache.WriteAsync(alpha, 1024, CancellationToken.None);

            var uploadOnly = await cache.TryReadAsync(alphaId, 1024, CancellationToken.None, pixelsRequired: false);
            var full = await cache.TryReadAsync(alphaId, 1024, CancellationToken.None);

            Assert.NotNull(uploadOnly);
            Assert.NotNull(full);
            Assert.Empty(uploadOnly.Rgba);
            Assert.Equal(rgba, full.Rgba);
            Assert.True(uploadOnly.HasAlpha);
            Assert.Equal(full.IsAlphaMask, uploadOnly.IsAlphaMask);
            Assert.Equal(WorldTextureAsset.BuildPickAlphaMask(size, size, rgba), uploadOnly.PickAlphaMask);
            Assert.Equal(full.Compressed!.Levels, uploadOnly.Compressed!.Levels);

            // Opaque entries skip the pixels without reading them.
            var opaqueId = Guid.NewGuid();
            var opaquePixels = (byte[])rgba.Clone();
            for (var texel = 0; texel < size * size; texel++)
            {
                opaquePixels[texel * 4 + 3] = 255;
            }

            await cache.WriteAsync(
                new WorldTextureAsset(opaqueId, size, size, opaquePixels, HasAlpha: false)
                {
                    Compressed = WorldTextureCompressor.Compress(size, size, opaquePixels, hasAlpha: false, mipLevels: null),
                },
                1024,
                CancellationToken.None);
            var opaque = await cache.TryReadAsync(opaqueId, 1024, CancellationToken.None, pixelsRequired: false);
            Assert.NotNull(opaque);
            Assert.Empty(opaque.Rgba);
            Assert.False(opaque.IsAlphaMask);
            Assert.Null(opaque.PickAlphaMask);
            Assert.NotNull(opaque.Compressed);

            // A host that cannot upload the chain still gets the pixels.
            WorldTextureCompressionSupport.BcAvailable = false;
            var noBc = await cache.TryReadAsync(alphaId, 1024, CancellationToken.None, pixelsRequired: false);
            Assert.NotNull(noBc);
            Assert.Equal(rgba, noBc.Rgba);
        }
        finally
        {
            WorldTextureCompressionSupport.BcAvailable = previous;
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

            // Entries placed behind the cache's back are found by a cache opened afterwards (its index lists them).
            cache = new DecodedTextureDiskCache(root);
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

            // Entries placed behind the cache's back are found by a cache opened afterwards (its index lists them).
            cache = new DecodedTextureDiskCache(root);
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
