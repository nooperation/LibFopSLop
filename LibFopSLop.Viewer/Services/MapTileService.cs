using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Avalonia.Media.Imaging;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Fetches and caches world map tiles from the grid's public tile server. Zoom 1 is one region per
    /// 256 px tile; zoom 8 covers 128 regions per tile.
    /// </summary>
    public sealed class MapTileService
    {
        // The world map keeps panning as the user explores; without a bound every tile ever fetched
        // stays cached for the session. The service keeps only the compressed JPEG bytes (tens of KB per
        // tile, versus 256 KB decoded); each request decodes a fresh bitmap off the UI thread that the
        // caller owns and may dispose (MapTileView disposes evicted tiles), so a shared cached bitmap can
        // never be handed out after another view disposed it.
        private const int MaximumCachedTiles = 512;
        private const long MaximumCachedTileBytes = 32L * 1024 * 1024;
        private static readonly HttpClient HttpClient = CreateHttpClient();
        private readonly UiImageCache<(int Zoom, int X, int Y), byte[]> _tiles =
            new(MaximumCachedTiles, MaximumCachedTileBytes, bytes => bytes.LongLength, "mapTiles");

        /// <summary>The bounded tile cache, for <see cref="MemoryBudget"/> registration.</summary>
        public ITrimmableCache TrimmableCache => _tiles;

        public MapTileService(string baseUrl = "https://map.secondlife.com/")
        {
            BaseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        }

        public string BaseUrl { get; }

        public Task<Bitmap?> GetTileAsync(double regionX, double regionY, int zoom, CancellationToken cancellationToken)
        {
            var level = MapTileMath.ClampZoom(zoom);
            var tileX = MapTileMath.AlignToTile((int)Math.Floor(regionX), level);
            var tileY = MapTileMath.AlignToTile((int)Math.Floor(regionY), level);
            return GetTileAsync(level, tileX, tileY, cancellationToken);
        }

        /// <summary>Compressed tiles currently retained by the service cache.</summary>
        public int CachedTileCount => _tiles.Count;

        /// <summary>
        /// Returns a newly decoded bitmap for the tile, owned by the caller. The download is shared and
        /// cached; the JPEG decode runs on a pool thread under <see cref="UiImageDecodeGate.Shared"/>.
        /// </summary>
        public async Task<Bitmap?> GetTileAsync(int zoom, int tileX, int tileY, CancellationToken cancellationToken)
        {
            var level = MapTileMath.ClampZoom(zoom);
            var alignedX = MapTileMath.AlignToTile(tileX, level);
            var alignedY = MapTileMath.AlignToTile(tileY, level);
            var key = (level, alignedX, alignedY);
            var task = _tiles.GetOrAdd(
                key,
                tileKey => DownloadTileAsync(tileKey.Zoom, tileKey.X, tileKey.Y));

            try
            {
                var bytes = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (bytes is not { Length: > 0 })
                {
                    return null;
                }

                return await UiImageDecodeGate.Shared
                    .RunAsync(() => DecodeTile(bytes), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"Map tile {level}/{alignedX}/{alignedY} could not be decoded: {exception.Message}");
                return null;
            }
        }

        public string GetTileUrl(int zoom, int tileX, int tileY)
        {
            return $"{BaseUrl}map-{zoom}-{tileX}-{tileY}-objects.jpg";
        }

        private static Bitmap DecodeTile(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return new Bitmap(stream);
        }

        private async Task<byte[]?> DownloadTileAsync(int zoom, int tileX, int tileY)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var bytes = await HttpClient
                    .GetByteArrayAsync(GetTileUrl(zoom, tileX, tileY), timeout.Token)
                    .ConfigureAwait(false);
                return bytes.Length == 0 ? null : bytes;
            }
            catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                // The map store answers this for a place without regions: an empty tile, kept for the session. Null
                // (every other failure) is asked for again after UiImageCache's retry delay.
                return [];
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Map tile {zoom}/{tileX}/{tileY} unavailable: {exception.Message}");
                return null;
            }
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient(new SocketsHttpHandler
            {
                Proxy = NetworkProxy.Web,
                MaxConnectionsPerServer = 6,
                EnableMultipleHttp2Connections = true,
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            })
            {
                Timeout = TimeSpan.FromSeconds(20),
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
            };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FopSLopViewer", "1.0"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));
            return client;
        }
    }
}
