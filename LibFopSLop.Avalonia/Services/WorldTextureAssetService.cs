using System.Diagnostics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    public sealed class WorldTextureAssetService
    {
        private const int MaximumCacheEntries = 256;
        private const long MaximumCacheBytes = 256L * 1024 * 1024;
        private const int MaximumSourceBytes = 32 * 1024 * 1024;
        private const int MaximumDimension = 4096;
        private const int MaximumAvatarBakedDimension = 512;

        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, CacheEntry> _cache = [];
        private readonly PriorityQueue<CacheEntry, (int Priority, long Sequence)> _downloads = new();
        private int _activeDownloads;
        private long _accessSequence;
        private long _completedBytes;

        public Task<WorldTextureAsset?> GetAsync(SecondLifeClient client, Guid assetId, CancellationToken cancellationToken, bool prioritize = false)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (assetId == Guid.Empty)
            {
                return Task.FromResult<WorldTextureAsset?>(null);
            }

            return GetOrCreateAsync(
                assetId,
                () => DownloadAndDecodeAsync(
                    assetId,
                    token => client.Inventory.GetTextureAsync(assetId, token),
                    maximumDimension: MaximumDimension,
                    retain: false),
                cancellationToken,
                prioritize);
        }

        /// <summary>
        /// Fetches a server-baked avatar texture from the login's agent-appearance service. These assets are not
        /// available through ViewerAsset or the public texture CDN; the service URL embeds the avatar and part.
        /// </summary>
        public Task<WorldTextureAsset?> GetAvatarBakedAsync(
            SecondLifeClient client,
            Guid avatarId,
            string textureName,
            Guid assetId,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (avatarId == Guid.Empty || assetId == Guid.Empty)
            {
                return Task.FromResult<WorldTextureAsset?>(null);
            }

            return GetOrCreateAsync(
                assetId,
                () => DownloadAndDecodeAsync(
                    assetId,
                    token => client.Inventory.GetAvatarBakedTextureAsync(avatarId, textureName, assetId, token),
                    maximumDimension: MaximumAvatarBakedDimension,
                    retain: true),
                cancellationToken,
                prioritize: true);
        }

        private async Task<WorldTextureAsset?> GetOrCreateAsync(
            Guid assetId,
            Func<Task<WorldTextureAsset?>> create,
            CancellationToken cancellationToken,
            bool prioritize)
        {
            Task<WorldTextureAsset?> task;
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var existing) == true)
                {
                    existing.LastAccess = ++_accessSequence;
                    task = existing.Task;
                    if (prioritize && !existing.Prioritize && !existing.Started)
                    {
                        existing.Prioritize = true;
                        _downloads.Enqueue(existing, (0, existing.LastAccess));
                    }
                }
                else
                {
                    var entry = new CacheEntry(create, ++_accessSequence, prioritize);
                    task = entry.Task;
                    _cache[assetId] = entry;
                    _downloads.Enqueue(entry, (prioritize ? 0 : 1, entry.LastAccess));
                    _ = task.ContinueWith(
                        completed => RecordCompletion(assetId, entry, completed),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    TrimCompletedEntries();
                }
                StartQueuedDownloads();
            }

            var texture = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return prioritize && texture is not null && !texture.Retain
                ? texture with { Retain = true }
                : texture;
        }

        private void StartQueuedDownloads()
        {
            while (_activeDownloads < 12 && _downloads.TryDequeue(out var entry, out _))
            {
                if (entry.Started)
                {
                    continue;
                }

                entry.Started = true;
                _activeDownloads++;
                _ = CompleteDownloadAsync(entry);
            }
        }

        private async Task CompleteDownloadAsync(CacheEntry entry)
        {
            try
            {
                entry.Completion.SetResult(await entry.Download().ConfigureAwait(false));
            }
            catch (Exception exception)
            {
                entry.Completion.SetException(exception);
            }
            finally
            {
                lock (_gate)
                {
                    _activeDownloads--;
                    StartQueuedDownloads();
                }
            }
        }

        private async Task<WorldTextureAsset?> DownloadAndDecodeAsync(
            Guid assetId,
            Func<CancellationToken, Task<byte[]>> download,
            int maximumDimension,
            bool retain)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var bytes = await download(timeout.Token).ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaximumSourceBytes)
                {
                    DiagnosticsHub.Record("texture", "Texture source size was rejected.", new
                    {
                        assetId,
                        bytes = bytes.Length,
                        maximum = MaximumSourceBytes,
                    });
                    return null;
                }

                var decoded = await Task.Run(() => TextureImageService.DecodeTextureToRgba(bytes)).ConfigureAwait(false);
                if (decoded is null
                    || decoded.Width > MaximumDimension
                    || decoded.Height > MaximumDimension
                    || decoded.Rgba.LongLength > MaximumCacheBytes)
                {
                    DiagnosticsHub.Record("texture", "Texture decoding was rejected.", new
                    {
                        assetId,
                        sourceBytes = bytes.Length,
                        width = decoded?.Width,
                        height = decoded?.Height,
                        decodedBytes = decoded?.Rgba.LongLength,
                    });
                    return null;
                }

                if (Math.Max(decoded.Width, decoded.Height) > maximumDimension)
                {
                    decoded = Downsample(decoded, maximumDimension);
                }

                return new WorldTextureAsset(assetId, decoded.Width, decoded.Height, decoded.Rgba, decoded.HasAlpha)
                {
                    Retain = retain,
                };
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("texture", "Texture download or decode failed.", new
                {
                    assetId,
                    type = exception.GetType().Name,
                    status = (exception as GridException)?.HttpStatus,
                    message = exception.Message,
                });
                Debug.WriteLine($"World texture {assetId} could not be loaded: {exception}");
                return null;
            }
        }

        /// <summary>Box-filter downscale used to keep several avatars' baked textures inside the CPU/GPU budgets.</summary>
        private static TextureImageService.DecodedTexture Downsample(TextureImageService.DecodedTexture source, int maximumDimension)
        {
            if (source.Width <= 0
                || source.Height <= 0
                || source.Rgba.Length != checked(source.Width * source.Height * 4)
                || maximumDimension <= 0)
            {
                return source;
            }

            var scale = maximumDimension / (float)Math.Max(source.Width, source.Height);
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            if (width == source.Width && height == source.Height)
            {
                return source;
            }

            var pixels = new byte[checked(width * height * 4)];
            for (var y = 0; y < height; y++)
            {
                var sourceYStart = y * source.Height / height;
                var sourceYEnd = Math.Max(sourceYStart + 1, (y + 1) * source.Height / height);
                for (var x = 0; x < width; x++)
                {
                    var sourceXStart = x * source.Width / width;
                    var sourceXEnd = Math.Max(sourceXStart + 1, (x + 1) * source.Width / width);
                    long red = 0;
                    long green = 0;
                    long blue = 0;
                    long alpha = 0;
                    var count = 0;
                    for (var sourceY = sourceYStart; sourceY < sourceYEnd; sourceY++)
                    {
                        var rowOffset = sourceY * source.Width * 4;
                        for (var sourceX = sourceXStart; sourceX < sourceXEnd; sourceX++)
                        {
                            var offset = rowOffset + sourceX * 4;
                            red += source.Rgba[offset];
                            green += source.Rgba[offset + 1];
                            blue += source.Rgba[offset + 2];
                            alpha += source.Rgba[offset + 3];
                            count++;
                        }
                    }

                    var destinationOffset = (y * width + x) * 4;
                    pixels[destinationOffset] = (byte)(red / count);
                    pixels[destinationOffset + 1] = (byte)(green / count);
                    pixels[destinationOffset + 2] = (byte)(blue / count);
                    pixels[destinationOffset + 3] = (byte)(alpha / count);
                }
            }

            return new TextureImageService.DecodedTexture(width, height, pixels, source.HasAlpha);
        }

        private void RecordCompletion(Guid assetId, CacheEntry entry, Task<WorldTextureAsset?> completed)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(assetId, out var current) == false || ReferenceEquals(current, entry) == false)
                {
                    return;
                }

                entry.ByteCount = completed.Status == TaskStatus.RanToCompletion ? completed.Result?.ByteCount ?? 0 : 0;
                _completedBytes += entry.ByteCount;
                TrimCompletedEntries();
            }
        }

        private void TrimCompletedEntries()
        {
            while (_cache.Count > MaximumCacheEntries || _completedBytes > MaximumCacheBytes)
            {
                var oldest = _cache
                    .Where(pair => pair.Value.Task.IsCompleted == true)
                    .OrderBy(pair => pair.Value.LastAccess)
                    .FirstOrDefault();
                if (oldest.Equals(default(KeyValuePair<Guid, CacheEntry>)))
                {
                    return;
                }

                _cache.Remove(oldest.Key);
                _completedBytes -= oldest.Value.ByteCount;
            }
        }

        private sealed class CacheEntry(Func<Task<WorldTextureAsset?>> download, long lastAccess, bool prioritize)
        {
            public Func<Task<WorldTextureAsset?>> Download { get; } = download;

            public TaskCompletionSource<WorldTextureAsset?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task<WorldTextureAsset?> Task => Completion.Task;

            public bool Started { get; set; }

            public bool Prioritize { get; set; } = prioritize;

            public long LastAccess { get; set; } = lastAccess;

            public long ByteCount { get; set; }
        }
    }
}
