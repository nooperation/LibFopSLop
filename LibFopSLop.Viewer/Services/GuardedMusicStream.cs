using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A parcel music stream that only ever connects to addresses that were agreed to (UF2). Media Foundation follows
    /// redirects and playlists by itself, so a trusted address could hand the listener on to a server that logs who came.
    /// Here the viewer makes every connection: each redirect and playlist entry is put to <see cref="StreamHopApproval"/>
    /// first, and Media Foundation only sees the audio through an address on this computer.
    /// </summary>
    public sealed class GuardedMusicStream : IDisposable
    {
        private const int MaximumHops = 8;
        private const int MaximumPlaylistBytes = 64 * 1024;
        private static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(20);

        private static readonly HttpClient Http = CreateClient();

        private readonly CancellationTokenSource _lifetime = new();
        private readonly HashSet<string> _approvedHosts = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        private readonly StreamHopApproval _approve;
        private TcpListener? _listener;
        private HttpResponseMessage? _firstResponse;
        private HttpResponseMessage? _playing;
        private string _contentType = string.Empty;
        private long _bytesRelayed;

        private GuardedMusicStream(StreamHopApproval approve)
        {
            _approve = approve;
        }

        /// <summary>The address Media Foundation plays, on this computer.</summary>
        public string LocalUrl { get; private set; } = string.Empty;

        /// <summary>The address the audio really comes from, after redirects and playlists.</summary>
        public Uri Source { get; private set; } = null!;

        public string ContentType => _contentType;

        /// <summary>The song the station says it plays, or empty.</summary>
        public string Title { get; private set; } = string.Empty;

        /// <summary>A new song title came in. Raised on a pool thread.</summary>
        public event Action? TitleChanged;

        /// <summary>A file with an end, not a station that goes on.</summary>
        public bool IsFile { get; private set; }

        public long BytesRelayed => Interlocked.Read(ref _bytesRelayed);

        /// <summary>
        /// Connects to <paramref name="address"/>, which the caller has cleared, and to nothing else without
        /// <paramref name="approve"/>. Throws <see cref="MusicStreamBlockedException"/> when a hop is refused.
        /// </summary>
        /// <param name="isServed">For a player that wants an address, <see cref="LocalUrl"/>; otherwise <see cref="CopyToAsync"/> gives the audio.</param>
        public static async Task<GuardedMusicStream> OpenAsync(Uri address, StreamHopApproval approve, CancellationToken cancellationToken, bool isServed = true)
        {
            var stream = new GuardedMusicStream(approve);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream._lifetime.Token);
                stream._approvedHosts.Add(LinkSafety.HostOf(address));
                stream._firstResponse = await stream.ConnectAsync(address, askForHops: true, linked.Token).ConfigureAwait(false);
                stream.IsFile = stream._firstResponse.Content.Headers.ContentLength is not null;
                if (isServed)
                {
                    stream.Listen();
                }

                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _lifetime.Cancel();
            _listener?.Stop();
            Interlocked.Exchange(ref _firstResponse, null)?.Dispose();
        }

        /// <summary>Hands the audio on to a player in this process, until the station ends it or this is disposed.</summary>
        public async Task CopyToAsync(Stream output)
        {
            using var upstream = Interlocked.Exchange(ref _firstResponse, null) ?? throw new InvalidOperationException("The audio was handed on already.");
            try
            {
                await RelayAsync(upstream, TitlesIn(upstream), output).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsEnd(exception))
            {
                NoteEnd(exception);
            }
        }

        /// <summary>Diagnostics: ends the connection from the far side, as a server does that goes away.</summary>
        internal void EndConnection()
        {
            _listener?.Stop();
            _playing?.Dispose();
        }

        private async Task<HttpResponseMessage> ConnectAsync(Uri address, bool askForHops, CancellationToken cancellationToken)
        {
            var current = address;
            for (var hop = 0; hop < MaximumHops; hop++)
            {
                var response = await SendAsync(current, cancellationToken).ConfigureAwait(false);
                Uri? next;
                try
                {
                    var status = (int)response.StatusCode;
                    if (status is >= 300 and < 400 && response.Headers.Location is { } location)
                    {
                        next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    }
                    else if (response.IsSuccessStatusCode == false)
                    {
                        throw new HttpRequestException($"The music server answered {status} {response.ReasonPhrase}.");
                    }
                    else if (IsPlaylist(response, current) == true)
                    {
                        next = ReadPlaylist(await ReadStartAsync(response, cancellationToken).ConfigureAwait(false), current)
                            ?? throw new HttpRequestException("The music address is a playlist this viewer cannot read.");
                    }
                    else
                    {
                        _contentType = AudioType(response)
                            ?? throw new HttpRequestException($"The music address did not return audio ({response.Content.Headers.ContentType?.MediaType ?? "unknown type"}).");
                        Source = current;
                        return response;
                    }
                }
                catch
                {
                    response.Dispose();
                    throw;
                }

                response.Dispose();
                if (LinkSafety.ParseWebAddress(next.AbsoluteUri) is not { } target)
                {
                    throw new HttpRequestException("The music server sent the player on to an address that is not a web address.");
                }

                current = await ClearHopAsync(current, target, askForHops).ConfigureAwait(false);
            }

            throw new HttpRequestException("The music server sent the player on too many times.");
        }

        private async Task<Uri> ClearHopAsync(Uri from, Uri to, bool askForHops)
        {
            // The same server already knows this computer's address, so only its rules matter; another one needs an answer.
            var host = LinkSafety.HostOf(to);
            bool known;
            lock (_approvedHosts)
            {
                known = _approvedHosts.Contains(host);
            }

            if (known == false && askForHops == false)
            {
                throw new MusicStreamBlockedException(to);
            }

            if (await _approve(from, to, known).ConfigureAwait(false) == false)
            {
                throw new MusicStreamBlockedException(to);
            }

            lock (_approvedHosts)
            {
                _approvedHosts.Add(host);
            }

            return to;
        }

        private static async Task<HttpResponseMessage> SendAsync(Uri address, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("Icy-MetaData", "1");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                return await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested == false)
            {
                throw new TimeoutException("The music server did not answer.");
            }
        }

        private void Listen()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            LocalUrl = $"http://127.0.0.1:{port}{_path}{ExtensionFor(_contentType)}";
            _ = AcceptAsync(_listener);
        }

        private async Task AcceptAsync(TcpListener listener)
        {
            try
            {
                while (_lifetime.IsCancellationRequested == false)
                {
                    var client = await listener.AcceptTcpClientAsync(_lifetime.Token).ConfigureAwait(false);
                    _ = ServeAsync(client);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The stream was stopped.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            HttpResponseMessage? upstream = null;
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    var output = client.GetStream();
                    var request = await ReadRequestLineAsync(output, _lifetime.Token).ConfigureAwait(false);
                    var parts = request.Split(' ');
                    if (parts.Length < 2 || parts[1].StartsWith(_path, StringComparison.Ordinal) == false)
                    {
                        await output.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _lifetime.Token).ConfigureAwait(false);
                        return;
                    }

                    // The player may connect more than once. Later connections go to the final address again, and only to
                    // servers that were already agreed to.
                    upstream = parts[0] == "HEAD" ? null : Interlocked.Exchange(ref _firstResponse, null)
                        ?? await ConnectAsync(Source, askForHops: false, _lifetime.Token).ConfigureAwait(false);
                    var header = new StringBuilder("HTTP/1.1 200 OK\r\nContent-Type: ").Append(_contentType)
                        .Append("\r\nCache-Control: no-store\r\nConnection: close\r\n");
                    var titles = upstream is null ? null : TitlesIn(upstream);
                    if (titles is null && upstream?.Content.Headers.ContentLength is { } length)
                    {
                        header.Append("Content-Length: ").Append(length).Append("\r\n");
                    }

                    await output.WriteAsync(Encoding.ASCII.GetBytes(header.Append("\r\n").ToString()), _lifetime.Token).ConfigureAwait(false);
                    if (upstream is null)
                    {
                        return;
                    }

                    await RelayAsync(upstream, titles, output).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (IsEnd(exception))
            {
                NoteEnd(exception);
            }
            finally
            {
                upstream?.Dispose();
            }
        }

        private async Task RelayAsync(HttpResponseMessage upstream, IcyTitles? titles, Stream output)
        {
            _playing = upstream;
            await using var input = await upstream.Content.ReadAsStreamAsync(_lifetime.Token).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            while (true)
            {
                // A lost network does not end the connection: without a limit the music would be silent for good.
                var read = await input.ReadAsync(buffer, _lifetime.Token).AsTask().WaitAsync(LongestSilence, _lifetime.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (titles is not null)
                {
                    read = titles.KeepAudio(buffer.AsSpan(0, read));
                    if (titles.Title != Title)
                    {
                        Title = titles.Title;
                        TitleChanged?.Invoke();
                    }
                }

                await output.WriteAsync(buffer.AsMemory(0, read), _lifetime.Token).ConfigureAwait(false);
                Interlocked.Add(ref _bytesRelayed, read);
            }
        }

        private static bool IsEnd(Exception exception) => exception is OperationCanceledException or IOException or HttpRequestException
            or SocketException or ObjectDisposedException or TimeoutException or MusicStreamBlockedException;

        private void NoteEnd(Exception exception)
        {
            if (_lifetime.IsCancellationRequested == false)
            {
                DiagnosticsHub.Record("parcel-music", "Music connection ended.", new { error = exception.Message });
            }
        }

        private static IcyTitles? TitlesIn(HttpResponseMessage response)
        {
            return response.Headers.TryGetValues("icy-metaint", out var values) == true
                && int.TryParse(values.FirstOrDefault(), out var interval) == true && interval > 0
                ? new IcyTitles(interval)
                : null;
        }

        private static async Task<string> ReadRequestLineAsync(NetworkStream input, CancellationToken cancellationToken)
        {
            var buffer = new byte[8 * 1024];
            var filled = 0;
            while (filled < buffer.Length)
            {
                var read = await input.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                filled += read;
                if (buffer.AsSpan(0, filled).IndexOf("\r\n\r\n"u8) >= 0)
                {
                    break;
                }
            }

            var text = Encoding.ASCII.GetString(buffer, 0, filled);
            var end = text.IndexOf("\r\n", StringComparison.Ordinal);
            return end < 0 ? text : text[..end];
        }

        private static async Task<string> ReadStartAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[MaximumPlaylistBytes];
            var filled = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            return Encoding.UTF8.GetString(buffer, 0, filled);
        }

        private static bool IsPlaylist(HttpResponseMessage response, Uri address)
        {
            var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? string.Empty;
            if (type.Contains("mpegurl", StringComparison.Ordinal) == true || type.Contains("scpls", StringComparison.Ordinal) == true)
            {
                return true;
            }

            var path = address.AbsolutePath;
            return (path.EndsWith(".pls", StringComparison.OrdinalIgnoreCase) == true || path.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) == true)
                && response.Content.Headers.ContentLength is null or <= MaximumPlaylistBytes;
        }

        /// <summary>The first address in a PLS or M3U playlist, or null. HLS playlists list segments, not a stream, and are refused.</summary>
        internal static Uri? ReadPlaylist(string text, Uri playlist)
        {
            if (text.Contains("#EXT-X-", StringComparison.Ordinal) == true)
            {
                return null;
            }

            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.StartsWith("File", StringComparison.OrdinalIgnoreCase) == true && line.Contains('=') == true)
                {
                    line = line[(line.IndexOf('=') + 1)..].Trim();
                }
                else if (line.Length == 0 || line[0] is '#' or '[' || (line.Contains('=') == true && line.Contains("://", StringComparison.Ordinal) == false))
                {
                    continue;
                }

                if (Uri.TryCreate(playlist, line, out var entry) == true && LinkSafety.ParseWebAddress(entry.AbsoluteUri) is { } address)
                {
                    return address;
                }
            }

            return null;
        }

        /// <summary>
        /// The audio type to give the player, or null for anything that is not plain audio: a type that names further
        /// addresses (ASX, HLS) would make Media Foundation connect to them by itself.
        /// </summary>
        private static string? AudioType(HttpResponseMessage response)
        {
            return response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() switch
            {
                "audio/mpeg" or "audio/mp3" or "audio/x-mpeg" or "audio/mpeg3" or "audio/x-mp3" => "audio/mpeg",
                "audio/aac" or "audio/aacp" or "audio/x-aac" or "audio/vnd.dlna.adts" => "audio/aac",
                "audio/mp4" or "audio/x-m4a" or "audio/m4a" => "audio/mp4",
                "audio/flac" or "audio/x-flac" => "audio/flac",
                "audio/wav" or "audio/x-wav" or "audio/wave" => "audio/wav",
                "audio/ogg" or "application/ogg" => "audio/ogg",
                // Shoutcast servers often name no type; MP3 is what they send then.
                null or "" or "application/octet-stream" or "unknown/unknown" => "audio/mpeg",
                _ => null,
            };
        }

        private static string ExtensionFor(string contentType)
        {
            return contentType switch
            {
                "audio/aac" => ".aac",
                "audio/mp4" => ".m4a",
                "audio/flac" => ".flac",
                "audio/wav" => ".wav",
                "audio/ogg" => ".ogg",
                _ => ".mp3",
            };
        }

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                Proxy = NetworkProxy.Web,
                AutomaticDecompression = DecompressionMethods.None,
                PlaintextStreamFilter = (context, _) => ValueTask.FromResult<Stream>(new IcyStatusStream(context.PlaintextStream)),
            };
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(ViewerIdentity.Channel, ViewerIdentity.Version));
            return client;
        }

        /// <summary>
        /// Shoutcast 1 servers answer "ICY 200 OK", which .NET refuses. This rewrites the first bytes of a connection to
        /// "HTTP/1.0 200 OK".
        /// </summary>
        internal sealed class IcyStatusStream(Stream inner) : Stream
        {
            private byte[]? _pending;
            private int _pendingOffset;
            private bool _checked;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (buffer.Length == 0)
                {
                    return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                }

                if (_checked == false)
                {
                    _checked = true;
                    var start = new byte[4];
                    var filled = 0;
                    while (filled < start.Length)
                    {
                        var read = await inner.ReadAsync(start.AsMemory(filled), cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        filled += read;
                        if (start.AsSpan(0, filled).SequenceEqual("ICY "u8[..filled]) == false)
                        {
                            break;
                        }
                    }

                    _pending = filled == 4 && start.AsSpan().SequenceEqual("ICY "u8) == true ? "HTTP/1.0 "u8.ToArray() : start[..filled];
                }

                if (_pending is { } pending)
                {
                    var count = Math.Min(buffer.Length, pending.Length - _pendingOffset);
                    pending.AsMemory(_pendingOffset, count).CopyTo(buffer);
                    _pendingOffset += count;
                    if (_pendingOffset >= pending.Length)
                    {
                        _pending = null;
                    }

                    if (count > 0)
                    {
                        return count;
                    }
                }

                return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => inner.WriteAsync(buffer, cancellationToken);

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.WriteAsync(buffer, offset, count, cancellationToken);

            public override void Flush() => inner.Flush();

            public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing == true)
                {
                    inner.Dispose();
                }

                base.Dispose(disposing);
            }

            public override async ValueTask DisposeAsync()
            {
                await inner.DisposeAsync().ConfigureAwait(false);
                await base.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Answers whether the stream may follow a server on to another address. <paramref name="knownHost"/> is true when this
    /// server was already connected to, so only a block rule should refuse it.
    /// </summary>
    public delegate Task<bool> StreamHopApproval(Uri from, Uri to, bool knownHost);

    public sealed class MusicStreamBlockedException(Uri address)
        : Exception($"The music server wanted to send you on to {LinkSafety.HostOf(address)}, which was not allowed.")
    {
        public Uri Address { get; } = address;
    }
}
