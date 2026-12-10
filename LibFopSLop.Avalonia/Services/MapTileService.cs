using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Fetches and caches world map tiles from the grid's public tile server. Zoom 1 is one region per
    /// 256 px tile; zoom 8 covers 128 regions per tile.
    /// </summary>
    public sealed class MapTileService
    {
        private static readonly HttpClient HttpClient = CreateHttpClient();
        private readonly ConcurrentDictionary<(int Zoom, int X, int Y), Task<Bitmap?>> _tiles = new();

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

        public async Task<Bitmap?> GetTileAsync(int zoom, int tileX, int tileY, CancellationToken cancellationToken)
        {
            var level = MapTileMath.ClampZoom(zoom);
            var alignedX = MapTileMath.AlignToTile(tileX, level);
            var alignedY = MapTileMath.AlignToTile(tileY, level);
            var task = _tiles.GetOrAdd(
                (level, alignedX, alignedY),
                key => LoadTileAsync(key.Zoom, key.X, key.Y));

            try
            {
                return await task.WaitAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        public string GetTileUrl(int zoom, int tileX, int tileY)
        {
            return $"{BaseUrl}map-{zoom}-{tileX}-{tileY}-objects.jpg";
        }

        private async Task<Bitmap?> LoadTileAsync(int zoom, int tileX, int tileY)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var bytes = await HttpClient
                    .GetByteArrayAsync(GetTileUrl(zoom, tileX, tileY), timeout.Token)
                    .ConfigureAwait(false);
                if (bytes.Length == 0)
                {
                    return null;
                }

                return await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    using var stream = new MemoryStream(bytes, writable: false);
                    return new Bitmap(stream);
                });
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
