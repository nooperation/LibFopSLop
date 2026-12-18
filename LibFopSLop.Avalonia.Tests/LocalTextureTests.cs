using LibFopSLop.Avalonia.Services;
using SkiaSharp;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LocalTextureTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "libfopslop-lt-tests-" + Guid.NewGuid().ToString("N"));

        public LocalTextureTests() => Directory.CreateDirectory(_directory);

        public void Dispose() => Directory.Delete(_directory, recursive: true);

        [Theory]
        [InlineData(512, 512)]
        [InlineData(700, 512)]
        [InlineData(900, 1024)]
        [InlineData(1000, 1024)]
        [InlineData(3, 4)]
        [InlineData(5000, 2048)]
        public void BiasedPowerOfTwoRoundsDownBelowOnePointSevenFive(int size, int expected)
        {
            Assert.Equal(expected, LocalImageDecoder.BiasedDimToPowerOfTwo(size, LocalImageDecoder.MaximumImageSize));
        }

        [Fact]
        public void DecodesPngAndScalesToPowerOfTwo()
        {
            var bytes = Png(300, 200, new SKColor(10, 200, 30, 255));
            var decoded = LocalImageDecoder.Decode(bytes);
            Assert.NotNull(decoded);
            Assert.Equal((256, 128), (decoded!.Width, decoded.Height));
            Assert.False(decoded.HasAlpha);
            Assert.InRange(decoded.Rgba[1], 195, 205);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void DecodesTgaRowOrderAndRle(bool topDown, bool rle)
        {
            // 2x2, 32-bit: top-left red, top-right green, bottom-left blue, bottom-right half-transparent white.
            byte[][] topToBottom =
            [
                [0, 0, 255, 255], [0, 255, 0, 255],
                [255, 0, 0, 255], [255, 255, 255, 128],
            ];
            var order = topDown ? new[] { 0, 1, 2, 3 } : new[] { 2, 3, 0, 1 };
            var data = new List<byte>();
            foreach (var index in order)
            {
                if (rle)
                {
                    data.Add(0);
                }

                data.AddRange(topToBottom[index]);
            }

            byte[] header = [0, 0, (byte)(rle ? 10 : 2), 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 32, (byte)(topDown ? 0x28 : 0x08)];
            var decoded = LocalImageDecoder.DecodeTga([.. header, .. data]);
            Assert.NotNull(decoded);
            Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 128 }, decoded!.Value.Rgba);
        }

        [Fact]
        public void DecodesTgaRepeatPacket()
        {
            byte[] header = [0, 0, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 1, 0, 24, 0x20];
            var decoded = LocalImageDecoder.DecodeTga([.. header, 0x82, 10, 20, 30]);
            Assert.NotNull(decoded);
            Assert.Equal(new byte[] { 30, 20, 10, 255, 30, 20, 10, 255, 30, 20, 10, 255 }, decoded!.Value.Rgba);
        }

        [Fact]
        public async Task HeartbeatGivesChangedFilesANewIdAndBreaksMissingOnes()
        {
            var registry = new LocalTextureRegistry();
            var path = Path.Combine(_directory, "a.png");
            File.WriteAllBytes(path, Png(64, 64, SKColors.Red));
            var (unit, error) = await registry.AddAsync(path);
            Assert.Null(error);
            Assert.NotNull(unit);
            var firstId = unit!.WorldId;
            Assert.True(registry.TryGetPath(firstId, out var found));
            Assert.Equal(Path.GetFullPath(path), found);
            Assert.Equal(0, await registry.Heartbeat());

            var swaps = new List<(Guid Old, Guid New)>();
            registry.WorldIdReplaced += (_, oldId, newId) => swaps.Add((oldId, newId));
            File.WriteAllBytes(path, Png(32, 32, SKColors.Blue));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal(1, await registry.Heartbeat());
            Assert.Equal((firstId, unit.WorldId), Assert.Single(swaps));
            Assert.NotEqual(firstId, unit.WorldId);
            // LT2: the retired id keeps resolving to the edited file so faces the swap could not rewrite reload it.
            Assert.True(registry.IsLocal(firstId));
            Assert.True(registry.TryGetPath(firstId, out var retiredPath));
            Assert.Equal(Path.GetFullPath(path), retiredPath);
            Assert.True(registry.IsLocal(unit.WorldId));
            Assert.Equal([firstId, unit.WorldId], registry.AllWorldIds(unit));
            Assert.Equal(32, unit.Width);

            File.Delete(path);
            await registry.Heartbeat();
            Assert.True(unit.Broken);

            Assert.True(registry.Remove(unit.TrackingId));
            Assert.Equal(Guid.Empty, swaps[^1].New);
            Assert.False(registry.IsLocal(unit.WorldId));
            Assert.False(registry.IsLocal(firstId));
            // Every id the removed unit had now shows the default texture (LL_LOCAL_REPLACE_ON_DEL).
            Assert.True(registry.IsRemoved(firstId));
            Assert.True(registry.IsRemoved(unit.WorldId));
            Assert.False(registry.IsRemoved(Guid.NewGuid()));
        }

        [Fact]
        public async Task UndecodableUpdatesRetryThenBreak()
        {
            var registry = new LocalTextureRegistry();
            var path = Path.Combine(_directory, "b.png");
            File.WriteAllBytes(path, Png(16, 16, SKColors.Red));
            var (unit, _) = await registry.AddAsync(path);
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            for (var beat = 0; beat <= LocalTextureRegistry.UpdateRetries; beat++)
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(beat + 1));
                await registry.Heartbeat();
            }

            Assert.True(unit!.Broken);
            var (rejected, error) = await registry.AddAsync(Path.Combine(_directory, "c.txt"));
            Assert.Null(rejected);
            Assert.NotNull(error);
        }

        [Fact]
        public void LocalSculptMapsDecodeBottomUpLikeGridMaps()
        {
            // LT2b: a non-JPEG2000 sculpt map is a local file; the map stores rows bottom-up (LLImageRaw order).
            using var bitmap = new SKBitmap(32, 32, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            bitmap.Erase(SKColors.Blue);
            for (var x = 0; x < 32; x++)
            {
                bitmap.SetPixel(x, 0, SKColors.Red);
            }

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            var mesh = LibFopSLop.Avalonia.World.SecondLifeAssetMeshDecoder.DecodeSculptMap(data.ToArray(), 1);
            var map = Assert.IsType<LibFopSLop.Avalonia.World.WorldSculptMap>(mesh.SculptMap);
            Assert.Equal((32, 32), (map.Width, map.Height));
            var topImageRow = (map.Height - 1) * map.Width * 4;
            Assert.Equal(255, map.Rgba[topImageRow]);
            Assert.Equal(0, map.Rgba[0]);
            Assert.Equal(255, map.Rgba[2]);
        }

        private static byte[] Png(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            bitmap.Erase(color);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
    }
}
