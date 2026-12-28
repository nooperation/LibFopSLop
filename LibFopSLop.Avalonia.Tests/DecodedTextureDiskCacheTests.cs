using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

[Collection(TextureCompressionSupportCollection.Name)]
public sealed class DecodedTextureDiskCacheTests
{
    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef-1024.rgba", "1024")]
    [InlineData("0123456789abcdef0123456789abcdef-256-start.rgba", "256 start")]
    [InlineData("0123456789abcdef0123456789abcdef-512-bake.rgba", "512 bake")]
    public async Task AFileOfTheOldLayoutMovesIntoTheStoreWhenItIsRead(string fileName, string entry)
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        var id = Guid.Parse("0123456789abcdef0123456789abcdef");
        try
        {
            var rgba = Enumerable.Range(0, 8 * 8 * 4).Select(index => (byte)index).ToArray();
            var directory = Path.Combine(root, "decoded-textures-v1");
            Directory.CreateDirectory(directory);
            // Magic, width, height, alpha, pixel bytes, no mips, not compressed, no levels
            int[] numbers = [8, 8, 0, rgba.Length, 0, 0, 0];
            var path = Path.Combine(directory, fileName);
            await File.WriteAllBytesAsync(path, [.. "LFTEX004"u8, .. numbers.SelectMany(BitConverter.GetBytes), .. rgba]);
            var (size, bake, preview) = (int.Parse(entry.Split(' ')[0]), entry.EndsWith("bake"), entry.EndsWith("start"));
            for (var start = 0; start < 2; start++)
            {
                using var cache = new DecodedTextureDiskCache(root);
                Assert.Equal([entry], cache.ListEntries(id));
                Assert.Null(cache.TryRead(id, size * 2, bake, preview));
                Assert.Equal(rgba, cache.TryRead(id, size, bake, preview)!.Rgba);
                Assert.False(File.Exists(path));
                await WaitUntilReadyAsync(cache, id, bake == false);
                Assert.Equal(1, cache.IndexedAssets);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef-1024.rgba.0f.tmp")]
    [InlineData("0123456789abcdef0123456789abcdef-1024-other.rgba")]
    [InlineData("not-a-texture.rgba")]
    [InlineData("texture.rgba")]
    public void OtherFilesAreLeftAlone(string fileName)
    {
        Assert.False(DecodedTextureDiskCache.TryParseOldName(fileName, out _));
    }

    private static async Task WaitUntilReadyAsync(DecodedTextureDiskCache cache, Guid assetId, bool expected)
    {
        for (var wait = 0; wait < 200 && (cache.IndexedAssets == 0 || cache.MayContain(assetId) != expected); wait++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(expected, cache.MayContain(assetId));
    }

    [Fact]
    public async Task ARemovedTextureIsGoneInEverySize_AndTheOthersStay()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var cache = new DecodedTextureDiskCache(root);
            var (id, other) = (Guid.NewGuid(), Guid.NewGuid());
            cache.Write(new WorldTextureAsset(id, 8, 8, new byte[8 * 8 * 4], HasAlpha: false), 256);
            cache.Write(new WorldTextureAsset(id, 8, 8, new byte[8 * 8 * 4], HasAlpha: false), 512);
            cache.Write(new WorldTextureAsset(other, 8, 8, new byte[8 * 8 * 4], HasAlpha: false), 256);

            cache.Remove(id);

            Assert.False(cache.MayContain(id));
            Assert.Empty(cache.ListEntries(id));
            Assert.Null(cache.TryRead(id, 256));
            Assert.NotNull(cache.TryRead(other, 256));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WritesAndReadsDecodedRgbaByDimension()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = new byte[4 * 4 * 4];
            for (var index = 0; index < rgba.Length; index++)
            {
                rgba[index] = (byte)(index * 17);
            }

            var source = new WorldTextureAsset(id, 4, 4, rgba, HasAlpha: true);
            cache.Write(source, 1024);

            var restored = cache.TryRead(id, 1024);

            Assert.NotNull(restored);
            Assert.Equal(id, restored.Id);
            Assert.Equal(4, restored.Width);
            Assert.Equal(4, restored.Height);
            Assert.True(restored.HasAlpha);
            Assert.Equal(rgba, restored.Rgba);

            // Low-quality tiers store their smaller copies under a separate key.
            Assert.Null(cache.TryRead(id, 512));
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
    public async Task PreviewsOfTheOldDecoderAreDeleted()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "decoded-textures-v1");
        Directory.CreateDirectory(directory);
        try
        {
            var spoiled = Path.Combine(directory, $"{Guid.NewGuid():N}-128-preview.rgba");
            var good = Path.Combine(directory, $"{Guid.NewGuid():N}-128.rgba");
            await File.WriteAllBytesAsync(spoiled, [1]);
            await File.WriteAllBytesAsync(good, [1]);
            using var cache = new DecodedTextureDiskCache(root);
            for (var wait = 0; wait < 200 && cache.IndexedAssets == 0; wait++)
            {
                await Task.Delay(20);
            }

            Assert.Equal(1, cache.IndexedAssets);
            for (var wait = 0; wait < 200 && File.Exists(spoiled); wait++)
            {
                await Task.Delay(20);
            }

            Assert.False(File.Exists(spoiled));
            Assert.True(File.Exists(good));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASmallerSizeComesFromALargerEntry(bool bake)
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        var previous = WorldTextureCompressionSupport.BcAvailable;
        WorldTextureCompressionSupport.BcAvailable = true;
        try
        {
            using var cache = new DecodedTextureDiskCache(root);
            const int width = 512;
            const int height = 256;
            var rgba = new byte[width * height * 4];
            for (var texel = 0; texel < width * height; texel++)
            {
                rgba[texel * 4] = (byte)(texel % width / 2);
                // The left half is solid, the right half is not there
                rgba[(texel * 4) + 3] = (byte)(texel % width < width / 2 ? 255 : 0);
            }

            var id = Guid.NewGuid();
            var asset = new WorldTextureAsset(id, width, height, rgba, HasAlpha: true)
            {
                Compressed = WorldTextureAssetService.CompressWithMipChain(width, height, rgba, WorldTextureCompression.Bc3),
            };
            cache.Write(asset, 512, bake, keepPixels: false);
            Assert.Null(cache.TryReadLarger(id, 512, bake));
            Assert.Null(cache.TryReadLarger(Guid.NewGuid(), 128, bake));

            var small = cache.TryReadLarger(id, 128, bake);
            Assert.NotNull(small);
            Assert.Equal((128, 64), (small.Width, small.Height));
            Assert.Equal((128, 64), (small.Compressed!.Width, small.Compressed.Height));
            Assert.Equal(asset.Compressed.Levels.Skip(2), small.Compressed.Levels);
            Assert.True(small.HasAlpha);
            Assert.Equal(asset.IsAlphaMask, small.IsAlphaMask);
            var pixels = new byte[128 * 64 * 4];
            for (var texel = 0; texel < 128 * 64; texel++)
            {
                pixels[(texel * 4) + 3] = (byte)(texel % 128 < 64 ? 255 : 0);
            }

            Assert.Equal(WorldTextureAsset.BuildPickAlphaMask(128, 64, pixels), small.PickAlphaMask);

            // The next visit finds it at its own size, and the larger one is still there
            var own = cache.TryRead(id, 128, bake, pixelsRequired: false);
            Assert.NotNull(own);
            Assert.Equal((128, 64, small.IsAlphaMask), (own.Width, own.Height, own.IsAlphaMask));
            Assert.Equal(small.Compressed.Levels, own.Compressed!.Levels);
            Assert.Equal(small.PickAlphaMask, own.PickAlphaMask);
            Assert.Equal(512, cache.TryRead(id, 512, bake, pixelsRequired: false)!.Width);
        }
        finally
        {
            WorldTextureCompressionSupport.BcAvailable = previous;
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OnlyACompressedChainWithThatLevelCanBeReduced()
    {
        var chain = new WorldCompressedTexture(WorldTextureCompression.Bc1, 256, 256, [new byte[32768]]);
        var single = new WorldTextureAsset(Guid.NewGuid(), 256, 256, [], HasAlpha: false) { Compressed = chain };
        Assert.Null(single.WithoutFinestLevels(128));
        Assert.Same(single, single.WithoutFinestLevels(256));
        Assert.Null(new WorldTextureAsset(Guid.NewGuid(), 256, 256, new byte[256 * 256 * 4], HasAlpha: false).WithoutFinestLevels(256));

        // One that still has its pixels keeps them, as large as the chain
        var rgba = Enumerable.Repeat((byte)200, 256 * 128 * 4).ToArray();
        var both = new WorldTextureAsset(Guid.NewGuid(), 256, 128, rgba, HasAlpha: false)
        {
            Compressed = WorldTextureAssetService.CompressWithMipChain(256, 128, rgba, WorldTextureCompression.Bc1),
        };
        var small = both.WithoutFinestLevels(64)!;
        Assert.Equal((64, 32, 64 * 32 * 4), (small.Width, small.Height, small.Rgba.Length));
        Assert.All(small.Rgba, static value => Assert.Equal(200, value));
        Assert.Equal(both.Compressed.Levels.Skip(2), small.Compressed!.Levels);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEntryWhosePixelsNobodyAskedForLosesThem(bool hasAlpha)
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        var previous = WorldTextureCompressionSupport.BcAvailable;
        WorldTextureCompressionSupport.BcAvailable = true;
        try
        {
            using var cache = new DecodedTextureDiskCache(root);
            const int size = 64;
            var rgba = new byte[size * size * 4];
            for (var texel = 0; texel < size * size; texel++)
            {
                rgba[(texel * 4) + 1] = (byte)texel;
                rgba[(texel * 4) + 3] = (byte)(hasAlpha && texel % 5 == 0 ? 0 : 255);
            }

            var asset = new WorldTextureAsset(Guid.NewGuid(), size, size, rgba, hasAlpha)
            {
                Compressed = WorldTextureCompressor.Compress(size, size, rgba, hasAlpha, mipLevels: null),
            };
            cache.Write(asset, 512);
            // Read for its pixels it stays as it is
            Assert.Equal(rgba, cache.TryRead(asset.Id, 512)!.Rgba);
            Assert.Equal(rgba, cache.TryRead(asset.Id, 512)!.Rgba);

            var first = cache.TryRead(asset.Id, 512, pixelsRequired: false)!;
            var written = cache.Measure();
            Assert.Null(cache.TryRead(asset.Id, 512));
            var second = cache.TryRead(asset.Id, 512, pixelsRequired: false)!;
            Assert.Equal(written, cache.Measure());
            Assert.Equal((first.Width, first.HasAlpha, first.IsAlphaMask), (second.Width, second.HasAlpha, second.IsAlphaMask));
            Assert.Equal(first.PickAlphaMask, second.PickAlphaMask);
            Assert.Equal(asset.Compressed!.Levels, second.Compressed!.Levels);
        }
        finally
        {
            WorldTextureCompressionSupport.BcAvailable = previous;
            Directory.Delete(root, recursive: true);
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
            using var cache = new DecodedTextureDiskCache(root);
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
            cache.Write(asset, 1024, keepPixels: false);
            var slimBytes = cache.Measure();

            var uploadOnly = cache.TryRead(id, 1024, pixelsRequired: false);
            Assert.NotNull(uploadOnly);
            Assert.Empty(uploadOnly.Rgba);
            Assert.True(uploadOnly.HasAlpha);
            Assert.Equal(asset.IsAlphaMask, uploadOnly.IsAlphaMask);
            Assert.Equal(WorldTextureAsset.BuildPickAlphaMask(size, size, rgba), uploadOnly.PickAlphaMask);
            Assert.Equal(asset.Compressed!.Levels, uploadOnly.Compressed!.Levels);

            // Pixel readers, and hosts whose context reported no S3TC, decode the asset instead. Before a context has
            // reported (login, World view not open yet) or after it is lost, a BC host still reads the slim entry.
            Assert.Null(cache.TryRead(id, 1024));
            WorldTextureCompressionSupport.ContextLost();
            Assert.NotNull(cache.TryRead(id, 1024, pixelsRequired: false));
            WorldTextureCompressionSupport.Configure(new WorldTextureCompressionCapabilities(false, false, false, false));
            Assert.Null(cache.TryRead(id, 1024, pixelsRequired: false));
            WorldTextureCompressionSupport.Configure(new WorldTextureCompressionCapabilities(true, false, false, false));

            // The full entry a pixel reader writes takes its place and is several times larger.
            cache.Write(asset, 1024);
            var fullBytes = cache.Measure() - slimBytes;
            Assert.True(fullBytes > slimBytes * 3, $"{fullBytes} vs {slimBytes}");
            Assert.Equal(rgba, cache.TryRead(id, 1024)!.Rgba);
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
            using var cache = new DecodedTextureDiskCache(root);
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
            cache.Write(alpha, 1024);

            // In this order: a read that does not want the pixels drops them from the entry
            var full = cache.TryRead(alphaId, 1024);
            var uploadOnly = cache.TryRead(alphaId, 1024, pixelsRequired: false);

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

            cache.Write(
                new WorldTextureAsset(opaqueId, size, size, opaquePixels, HasAlpha: false)
                {
                    Compressed = WorldTextureCompressor.Compress(size, size, opaquePixels, hasAlpha: false, mipLevels: null),
                },
                1024);
            var opaque = cache.TryRead(opaqueId, 1024, pixelsRequired: false);
            Assert.NotNull(opaque);
            Assert.Empty(opaque.Rgba);
            Assert.False(opaque.IsAlphaMask);
            Assert.Null(opaque.PickAlphaMask);
            Assert.NotNull(opaque.Compressed);

            // A host that cannot upload the chain still gets the pixels.
            cache.Write(alpha, 1024);
            WorldTextureCompressionSupport.BcAvailable = false;
            var noBc = cache.TryRead(alphaId, 1024, pixelsRequired: false);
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
            using var cache = new DecodedTextureDiskCache(root);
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
            cache.Write(source, 1024);

            // Header (36) + RGBA (256) + two length-prefixed compressed levels; no RGBA mip block. And the store's 16 + 40.
            Assert.Equal(36 + rgba.Length + (2 * (4 + 8)) + 56, cache.Measure());

            var restored = cache.TryRead(id, 1024);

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
            using var cache = new DecodedTextureDiskCache(root);
            var id = Guid.NewGuid();
            var rgba = new byte[12 * 4 * 4];
            rgba[3] = 128;
            var level = new byte[3 * 16];
            level[0] = 42;
            var source = new WorldTextureAsset(id, 12, 4, rgba, HasAlpha: true)
            {
                Compressed = new WorldCompressedTexture(WorldTextureCompression.Bc3, 12, 4, [level]),
            };
            cache.Write(source, 1024);

            var restored = cache.TryRead(id, 1024);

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
            using var cache = new DecodedTextureDiskCache(root);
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
            cache.Write(source, 1024);

            var restored = cache.TryRead(id, 1024);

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
    public async Task RejectsVersionTwoEntriesWrittenByTheBrokenConversion()
    {
        var root = Path.Combine(Path.GetTempPath(), "fopslop-decoded-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var cache = new DecodedTextureDiskCache(root);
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
            Assert.Null(cache.TryRead(id, 1024));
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
            using var cache = new DecodedTextureDiskCache(root);

            Assert.Null(cache.TryRead(Guid.NewGuid(), 1024));

            var directory = Path.Combine(root, "decoded-textures-v1");
            Directory.CreateDirectory(directory);
            var id = Guid.NewGuid();
            var path = Path.Combine(directory, $"{id:N}-1024.rgba");
            await File.WriteAllBytesAsync(path, "not a texture"u8.ToArray());

            Assert.Null(cache.TryRead(id, 1024));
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
