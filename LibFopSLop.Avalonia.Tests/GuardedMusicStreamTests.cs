using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class GuardedMusicStreamTests
    {
        private static readonly byte[] Audio = Encoding.ASCII.GetBytes("not really mp3 data");

        [Fact]
        public async Task PlaysThroughThisComputer()
        {
            using var server = new TestServer(_ => TestServer.Ok("audio/mpeg", Audio));
            var asked = 0;
            using var stream = await GuardedMusicStream.OpenAsync(server.Url("127.0.0.1", "/live"), (_, _, _) => Task.FromResult(++asked > 0), TestContextToken);
            Assert.True(stream.IsFile);
            Assert.Equal(Audio, await ReadAsync(stream.LocalUrl));
            // A player may connect again.
            Assert.Equal(Audio, await ReadAsync(stream.LocalUrl));
            Assert.Equal(0, asked);
            Assert.Equal(2, server.Requests.Count);
        }

        [Fact]
        public async Task ARefusedRedirectIsNeverContacted()
        {
            using var tracker = new TestServer(_ => TestServer.Ok("audio/mpeg", Audio));
            using var server = new TestServer(_ => TestServer.Redirect(tracker.Url("localhost", "/who")));
            var hops = new List<(string Host, bool Known)>();
            await Assert.ThrowsAsync<MusicStreamBlockedException>(() => GuardedMusicStream.OpenAsync(
                server.Url("127.0.0.1", "/live"),
                (_, to, known) =>
                {
                    hops.Add((to.Host, known));
                    return Task.FromResult(false);
                },
                TestContextToken));
            Assert.Equal([("localhost", false)], hops);
            Assert.Empty(tracker.Requests);
        }

        [Fact]
        public async Task AnAllowedRedirectIsFollowed()
        {
            using var other = new TestServer(_ => TestServer.Ok("audio/aacp", Audio));
            using var server = new TestServer(_ => TestServer.Redirect(other.Url("localhost", "/live")));
            using var stream = await GuardedMusicStream.OpenAsync(server.Url("127.0.0.1", "/"), (_, _, _) => Task.FromResult(true), TestContextToken);
            Assert.Equal("localhost", stream.Source.Host);
            Assert.Equal("audio/aac", stream.ContentType);
            Assert.EndsWith(".aac", stream.LocalUrl);
            Assert.Equal(Audio, await ReadAsync(stream.LocalUrl));
        }

        [Fact]
        public async Task APlaylistEntryIsAskedAboutLikeARedirect()
        {
            using var tracker = new TestServer(_ => TestServer.Ok("audio/mpeg", Audio));
            var playlist = Encoding.ASCII.GetBytes($"[playlist]\nNumberOfEntries=1\nFile1={tracker.Url("localhost", "/x")}\n");
            using var server = new TestServer(_ => TestServer.Ok("audio/x-scpls", playlist));
            await Assert.ThrowsAsync<MusicStreamBlockedException>(() => GuardedMusicStream.OpenAsync(
                server.Url("127.0.0.1", "/listen.pls"), (_, _, _) => Task.FromResult(false), TestContextToken));
            Assert.Empty(tracker.Requests);
        }

        [Fact]
        public async Task ALaterConnectionCannotGoToANewServer()
        {
            using var tracker = new TestServer(_ => TestServer.Ok("audio/mpeg", Audio));
            var count = 0;
            using var server = new TestServer(_ => ++count == 1 ? TestServer.Ok("audio/mpeg", Audio) : TestServer.Redirect(tracker.Url("localhost", "/who")));
            using var stream = await GuardedMusicStream.OpenAsync(server.Url("127.0.0.1", "/"), (_, _, _) => Task.FromResult(true), TestContextToken);
            Assert.Equal(Audio, await ReadAsync(stream.LocalUrl));
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => ReadAsync(stream.LocalUrl));
            Assert.Empty(tracker.Requests);
        }

        [Fact]
        public async Task ShoutcastAnswersAreUnderstood()
        {
            using var server = new TestServer(_ => [.. "ICY 200 OK\r\nicy-name: Test\r\ncontent-type: audio/mpeg\r\n\r\n"u8, .. Audio]);
            using var stream = await GuardedMusicStream.OpenAsync(server.Url("127.0.0.1", "/;"), (_, _, _) => Task.FromResult(true), TestContextToken);
            Assert.False(stream.IsFile);
            Assert.Equal(Audio, await ReadAsync(stream.LocalUrl));
        }

        [Fact]
        public async Task SongTitlesAreTakenOutOfTheAudio()
        {
            // Audio in sixes: an empty block, one with a title, and a last piece
            var title = Encoding.UTF8.GetBytes("StreamTitle='Björk - It's Oh So Quiet';StreamUrl='';");
            var block = new byte[(title.Length + 15) / 16 * 16];
            title.CopyTo(block, 0);
            byte[] body = [.. Audio[..6], 0, .. Audio[6..12], (byte)(block.Length / 16), .. block, .. Audio[12..18]];
            using var server = new TestServer(_ => [.. "ICY 200 OK\r\nicy-metaint: 6\r\ncontent-type: audio/mpeg\r\n\r\n"u8, .. body]);
            using var stream = await GuardedMusicStream.OpenAsync(server.Url("127.0.0.1", "/"), (_, _, _) => Task.FromResult(true), TestContextToken);
            Assert.Equal(Audio[..18], await ReadAsync(stream.LocalUrl));
            Assert.Equal("Björk - It's Oh So Quiet", stream.Title);
        }

        [Fact]
        public void TitlesSurviveAnyCutOfTheStream()
        {
            byte[] block = [2, .. "StreamTitle='caf\u00e9';".Select(static character => (byte)character), .. new byte[13]];
            Assert.Equal(33, block.Length);
            byte[] whole = [1, 2, 3, .. block, 4, 5, 6, 0, 7];
            for (var size = 1; size <= whole.Length; size++)
            {
                var titles = new IcyTitles(3);
                var audio = new List<byte>();
                foreach (var piece in whole.Chunk(size))
                {
                    audio.AddRange(piece[..titles.KeepAudio(piece)]);
                }

                Assert.Equal([1, 2, 3, 4, 5, 6, 7], audio);
                Assert.Equal("caf\u00e9", titles.Title);
            }
        }

        [Theory]
        [InlineData("text/html")]
        [InlineData("video/x-ms-asf")]
        [InlineData("application/vnd.apple.mpegurl")]
        public async Task AnythingButAudioIsRefused(string type)
        {
            using var server = new TestServer(_ => TestServer.Ok(type, "#EXTM3U\n#EXT-X-VERSION:3\nseg.ts\n"u8.ToArray()));
            await Assert.ThrowsAsync<HttpRequestException>(() => GuardedMusicStream.OpenAsync(
                server.Url("127.0.0.1", "/"), (_, _, _) => Task.FromResult(true), TestContextToken));
        }

        [Fact]
        public async Task OtherLocalRequestsGetNothing()
        {
            using var server = new TestServer(_ => TestServer.Ok("audio/mpeg", Audio));
            using var stream = await GuardedMusicStream.OpenAsync(server.Url("127.0.0.1", "/"), (_, _, _) => Task.FromResult(true), TestContextToken);
            var guess = new Uri(new Uri(stream.LocalUrl), "/other.mp3");
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => ReadAsync(guess.AbsoluteUri));
        }

        private static CancellationToken TestContextToken => new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token;

        private static async Task<byte[]> ReadAsync(string url)
        {
            using var http = new HttpClient();
            return await http.GetByteArrayAsync(url, TestContextToken);
        }

        private sealed class TestServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Func<string, byte[]> _answer;

            public TestServer(Func<string, byte[]> answer)
            {
                _answer = answer;
                _listener = new TcpListener(IPAddress.IPv6Any, 0);
                _listener.Server.DualMode = true;
                _listener.Start();
                _ = AcceptAsync();
            }

            public List<string> Requests { get; } = [];

            public Uri Url(string host, string path) => new($"http://{host}:{((IPEndPoint)_listener.LocalEndpoint).Port}{path}");

            public static byte[] Ok(string type, byte[] body) =>
                [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), .. body];

            public static byte[] Redirect(Uri to) =>
                Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {to}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

            public void Dispose() => _listener.Stop();

            private async Task AcceptAsync()
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        var stream = client.GetStream();
                        var buffer = new byte[4096];
                        var read = await stream.ReadAsync(buffer);
                        var line = Encoding.ASCII.GetString(buffer, 0, read).Split('\r')[0];
                        Requests.Add(line);
                        await stream.WriteAsync(_answer(line));
                        client.Client.Shutdown(SocketShutdown.Send);
                    }
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException or IOException)
                {
                }
            }
        }
    }
}
