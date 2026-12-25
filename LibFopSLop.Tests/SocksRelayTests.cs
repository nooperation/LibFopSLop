using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Tests
{
    public sealed class SocksRelayTests
    {
        private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

        [Fact]
        public async Task HubSendsAndReceivesThroughTheProxy()
        {
            using var timeout = new CancellationTokenSource(s_timeout);
            using var proxy = new FakeProxy();
            using var region = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var hub = new DatagramHub();
            hub.UseRelay(await SocksRelay.ConnectAsync(proxy.Address, timeout.Token));
            using var transport = hub.Open((IPEndPoint)region.Client.LocalEndPoint!);

            await transport.SendAsync([1, 2, 3], timeout.Token);
            var arrived = await region.ReceiveAsync(timeout.Token);
            Assert.Equal([1, 2, 3], arrived.Buffer);
            // The region sees the proxy, not the hub
            Assert.NotEqual(hub.LocalEndPoint.Port, arrived.RemoteEndPoint.Port);

            await region.SendAsync(new byte[] { 9, 8 }, arrived.RemoteEndPoint, timeout.Token);
            Assert.Equal([9, 8], await transport.ReceiveAsync(timeout.Token));
        }

        [Fact]
        public async Task HubIsDirectAgainWithoutAProxy()
        {
            using var timeout = new CancellationTokenSource(s_timeout);
            using var proxy = new FakeProxy();
            using var region = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var hub = new DatagramHub();
            hub.UseRelay(await SocksRelay.ConnectAsync(proxy.Address, timeout.Token));
            hub.UseRelay(null);
            using var transport = hub.Open((IPEndPoint)region.Client.LocalEndPoint!);

            await transport.SendAsync([4], timeout.Token);

            Assert.Equal(hub.LocalEndPoint.Port, (await region.ReceiveAsync(timeout.Token)).RemoteEndPoint.Port);
        }

        [Fact]
        public async Task UserNameAndPasswordAreChecked()
        {
            using var proxy = new FakeProxy("me", "hunter2");

            using (await SocksRelay.ConnectAsync(proxy.Address with { UserName = "me", Password = "hunter2" }, CancellationToken.None))
            {
            }

            await AssertRefusedAsync(proxy.Address with { UserName = "me", Password = "wrong" }, "does not accept");
            await AssertRefusedAsync(proxy.Address, "wants a user name");
        }

        [Fact]
        public async Task AProxyWithoutUdpSaysSo()
        {
            using var proxy = new FakeProxy { Answer = 7 };

            await AssertRefusedAsync(proxy.Address, "not the UDP");
        }

        [Fact]
        public async Task NothingAtTheAddressIsAProxyFailure()
        {
            int port;
            using (var probe = new FakeProxy())
            {
                port = probe.Address.Port;
            }

            await AssertRefusedAsync(new SocksProxy("127.0.0.1", port), string.Empty);
        }

        [Fact]
        public void HeaderHasTheAddressInNetworkOrder()
        {
            var target = new IPEndPoint(IPAddress.Parse("10.1.2.3"), 13000);

            var packet = SocksRelay.Wrap([7], target);

            Assert.Equal([0, 0, 0, 1, 10, 1, 2, 3, 0x32, 0xC8, 7], packet);
            Assert.True(SocksRelay.TryReadHeader(packet, out var source));
            Assert.Equal(target, source);
        }

        [Theory]
        [InlineData(new byte[] { 0, 0, 1, 1, 10, 1, 2, 3, 0, 1, 7 })]
        [InlineData(new byte[] { 0, 0, 0, 3, 10, 1, 2, 3, 0, 1, 7 })]
        [InlineData(new byte[] { 0, 0, 0, 1, 10, 1, 2, 3, 0, 1 })]
        public void SplitForeignAndEmptyDatagramsAreRefused(byte[] packet)
        {
            Assert.False(SocksRelay.TryReadHeader(packet, out _));
        }

        [Fact]
        public void ThePasswordIsNotPartOfTheText()
        {
            Assert.Equal("host:1080", new SocksProxy("host", 1080, "me", "hunter2").ToString());
        }

        private static async Task AssertRefusedAsync(SocksProxy proxy, string reason)
        {
            var error = await Assert.ThrowsAsync<GridException>(() => SocksRelay.ConnectAsync(proxy, CancellationToken.None));
            Assert.Equal(GridErrorCode.ProxyFailure, error.Code);
            Assert.Contains(reason, error.ServerMessage);
        }

        /// <summary>Enough of a SOCKS 5 proxy for one client: UDP ASSOCIATE with one relay socket.</summary>
        private sealed class FakeProxy : IDisposable
        {
            private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            private readonly UdpClient _relay = new(new IPEndPoint(IPAddress.Loopback, 0));
            private readonly CancellationTokenSource _stop = new();
            private readonly string? _name;
            private readonly string? _password;

            public FakeProxy(string? name = null, string? password = null)
            {
                _name = name;
                _password = password;
                _listener.Start();
                _ = AcceptAsync();
                _ = RelayAsync();
            }

            public byte Answer { get; init; }

            public SocksProxy Address => new("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port);

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Stop();
                _relay.Dispose();
            }

            private async Task AcceptAsync()
            {
                try
                {
                    while (true)
                    {
                        _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
                    }
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                }
            }

            private async Task ServeAsync(TcpClient client)
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        var greeting = await ReadAsync(stream, 3);
                        var wanted = _name is null ? (byte)0 : (byte)2;
                        await stream.WriteAsync(new byte[] { 5, greeting[2] == wanted ? wanted : (byte)255 }, _stop.Token);
                        if (_name is not null)
                        {
                            var name = await ReadAsync(stream, (await ReadAsync(stream, 2))[1]);
                            var password = await ReadAsync(stream, (await ReadAsync(stream, 1))[0]);
                            var isRight = Encoding.UTF8.GetString(name) == _name && Encoding.UTF8.GetString(password) == _password;
                            await stream.WriteAsync(new byte[] { 1, isRight ? (byte)0 : (byte)1 }, _stop.Token);
                        }

                        await ReadAsync(stream, 10);
                        // An address that the client cannot use, as proxies behind a router give
                        var answer = new byte[] { 5, Answer, 0, 1, 0, 0, 0, 0, 0, 0 };
                        BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(8), (ushort)((IPEndPoint)_relay.Client.LocalEndPoint!).Port);
                        await stream.WriteAsync(answer, _stop.Token);
                        await stream.ReadAsync(new byte[1], _stop.Token);
                    }
                    catch (Exception exception) when (exception is OperationCanceledException or IOException)
                    {
                    }
                }
            }

            private async Task RelayAsync()
            {
                IPEndPoint? client = null;
                try
                {
                    while (true)
                    {
                        var packet = await _relay.ReceiveAsync(_stop.Token);
                        if (client is null || packet.RemoteEndPoint.Equals(client))
                        {
                            client = packet.RemoteEndPoint;
                            Assert.True(SocksRelay.TryReadHeader(packet.Buffer, out var target));
                            await _relay.SendAsync(packet.Buffer.AsMemory(SocksRelay.HeaderLength), target, _stop.Token);
                        }
                        else
                        {
                            await _relay.SendAsync(SocksRelay.Wrap(packet.Buffer, packet.RemoteEndPoint), client, _stop.Token);
                        }
                    }
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                }
            }

            private async Task<byte[]> ReadAsync(NetworkStream stream, int length)
            {
                var buffer = new byte[length];
                await stream.ReadExactlyAsync(buffer, _stop.Token);
                return buffer;
            }
        }
    }
}
