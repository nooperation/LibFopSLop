using System.Net;
using System.Net.Sockets;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Tests
{
    public sealed class DatagramHubTests
    {
        private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(5);

        [Fact]
        public void UsesTheWantedPortUntilItIsTaken()
        {
            using var any = new DatagramHub();
            using var probe = new DatagramHub();
            var wanted = probe.LocalEndPoint.Port;
            probe.Dispose();

            using var first = new DatagramHub(wanted);
            using var second = new DatagramHub(wanted);

            Assert.Equal(wanted, first.LocalEndPoint.Port);
            Assert.NotEqual(wanted, second.LocalEndPoint.Port);
            Assert.NotEqual(0, second.LocalEndPoint.Port);
        }

        [Fact]
        public async Task GoesOnWithANewSocket()
        {
            var token = TestContext.Current.CancellationToken;
            using var hub = new DatagramHub();
            using var region = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            region.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            using var transport = hub.Open((IPEndPoint)region.LocalEndPoint!);
            var before = hub.LocalEndPoint.Port;
            hub.Reopen();
            Assert.NotEqual(before, hub.LocalEndPoint.Port);
            Assert.Equal(IPAddress.Loopback, hub.FindLocalAddress((IPEndPoint)region.LocalEndPoint!));

            await transport.SendAsync([1], token);
            var buffer = new byte[4];
            var received = await region.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), token).AsTask().WaitAsync(ReceiveTimeout, token);
            Assert.Equal(hub.LocalEndPoint.Port, ((IPEndPoint)received.RemoteEndPoint).Port);
            await region.SendToAsync(new byte[] { 2 }, received.RemoteEndPoint, token);
            Assert.Equal([2], await transport.ReceiveAsync(token).AsTask().WaitAsync(ReceiveTimeout, token));
        }

        [Fact]
        public void EndPointCacheReturnsOneInstancePerDistinctAddress()
        {
            var cache = new SocketAddressEndPointCache();
            var first = new IPEndPoint(IPAddress.Parse("10.1.2.3"), 13000);
            var second = new IPEndPoint(IPAddress.Parse("10.1.2.3"), 13001);

            var resolvedFirst = cache.Resolve(first.Serialize());
            var resolvedAgain = cache.Resolve(first.Serialize());
            var resolvedSecond = cache.Resolve(second.Serialize());

            Assert.Equal(first, resolvedFirst);
            Assert.Same(resolvedFirst, resolvedAgain);
            Assert.Equal(second, resolvedSecond);
            Assert.NotSame(resolvedFirst, resolvedSecond);
            Assert.Equal(2, cache.Count);
        }

        [Fact]
        public void EndPointCacheCopiesTheReusedReceiveAddress()
        {
            var cache = new SocketAddressEndPointCache();
            var first = new IPEndPoint(IPAddress.Parse("192.168.0.10"), 9000);
            var second = new IPEndPoint(IPAddress.Parse("192.168.0.11"), 9001);

            // The receive loop overwrites one SocketAddress in place; a stored reference would corrupt the cache key.
            var reused = first.Serialize();
            var resolvedFirst = cache.Resolve(reused);
            second.Serialize().Buffer.CopyTo(reused.Buffer);
            var resolvedSecond = cache.Resolve(reused);

            Assert.Equal(second, resolvedSecond);
            Assert.Same(resolvedFirst, cache.Resolve(first.Serialize()));
            Assert.Same(resolvedSecond, cache.Resolve(second.Serialize()));
        }

        [Fact]
        public void EndPointCacheStartsOverAtCapacity()
        {
            var cache = new SocketAddressEndPointCache(capacity: 2);
            var first = cache.Resolve(new IPEndPoint(IPAddress.Loopback, 1).Serialize());
            cache.Resolve(new IPEndPoint(IPAddress.Loopback, 2).Serialize());
            Assert.Equal(2, cache.Count);

            var third = cache.Resolve(new IPEndPoint(IPAddress.Loopback, 3).Serialize());
            Assert.Equal(1, cache.Count);
            Assert.Equal(new IPEndPoint(IPAddress.Loopback, 3), third);

            var firstAgain = cache.Resolve(new IPEndPoint(IPAddress.Loopback, 1).Serialize());
            Assert.Equal(first, firstAgain);
            Assert.NotSame(first, firstAgain);
        }

        [Fact]
        public async Task HubRoutesDatagramsToTheCircuitOfTheirSourceEndpoint()
        {
            using var hub = new DatagramHub();
            using var simulatorA = CreateLoopbackSocket();
            using var simulatorB = CreateLoopbackSocket();
            using var transportA = hub.Open((IPEndPoint)simulatorA.LocalEndPoint!);
            using var transportB = hub.Open((IPEndPoint)simulatorB.LocalEndPoint!);
            var hubEndPoint = new IPEndPoint(IPAddress.Loopback, hub.LocalEndPoint.Port);
            using var timeout = new CancellationTokenSource(ReceiveTimeout);

            // Several datagrams per sender exercise the cached endpoint path after the first lookup.
            for (byte i = 0; i < 3; i++)
            {
                await simulatorB.SendToAsync(new byte[] { 0xB0, i }, SocketFlags.None, hubEndPoint, timeout.Token);
                await simulatorA.SendToAsync(new byte[] { 0xA0, i, 0xFF }, SocketFlags.None, hubEndPoint, timeout.Token);
            }

            for (byte i = 0; i < 3; i++)
            {
                Assert.Equal(new byte[] { 0xA0, i, 0xFF }, await transportA.ReceiveAsync(timeout.Token));
                Assert.Equal(new byte[] { 0xB0, i }, await transportB.ReceiveAsync(timeout.Token));
            }
        }

        [Fact]
        public async Task HubReportsUnroutedSourcesWithTheirEndpoint()
        {
            using var hub = new DatagramHub();
            using var routed = CreateLoopbackSocket();
            using var stranger = CreateLoopbackSocket();
            using var transport = hub.Open((IPEndPoint)routed.LocalEndPoint!);
            var unrouted = new TaskCompletionSource<(byte[] Datagram, IPEndPoint Source)>(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.Unrouted = (datagram, source) => unrouted.TrySetResult((datagram, source));
            var hubEndPoint = new IPEndPoint(IPAddress.Loopback, hub.LocalEndPoint.Port);
            using var timeout = new CancellationTokenSource(ReceiveTimeout);

            await stranger.SendToAsync(new byte[] { 1, 2, 3 }, SocketFlags.None, hubEndPoint, timeout.Token);
            await routed.SendToAsync(new byte[] { 4 }, SocketFlags.None, hubEndPoint, timeout.Token);

            var (payload, sourceEndPoint) = await unrouted.Task.WaitAsync(timeout.Token);
            Assert.Equal(new byte[] { 1, 2, 3 }, payload);
            Assert.Equal((IPEndPoint)stranger.LocalEndPoint!, sourceEndPoint);
            Assert.Equal(new byte[] { 4 }, await transport.ReceiveAsync(timeout.Token));
        }

        [Fact]
        public async Task HubTransportSendsFromTheSharedSocketToItsEndpoint()
        {
            using var hub = new DatagramHub();
            using var simulator = CreateLoopbackSocket();
            using var transport = hub.Open((IPEndPoint)simulator.LocalEndPoint!);
            using var timeout = new CancellationTokenSource(ReceiveTimeout);

            await transport.SendAsync(new byte[] { 7, 8, 9 }, timeout.Token);

            var buffer = new byte[16];
            var result = await simulator.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), timeout.Token);
            Assert.Equal(new byte[] { 7, 8, 9 }, buffer.AsSpan(0, result.ReceivedBytes).ToArray());
            Assert.Equal(hub.LocalEndPoint.Port, ((IPEndPoint)result.RemoteEndPoint).Port);
        }

        [Fact]
        public async Task ClosedRouteFallsBackToUnrouted()
        {
            using var hub = new DatagramHub();
            using var simulator = CreateLoopbackSocket();
            var simulatorEndPoint = (IPEndPoint)simulator.LocalEndPoint!;
            var transport = hub.Open(simulatorEndPoint);
            transport.Dispose();
            var unrouted = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.Unrouted = (_, source) => unrouted.TrySetResult(source);
            var hubEndPoint = new IPEndPoint(IPAddress.Loopback, hub.LocalEndPoint.Port);
            using var timeout = new CancellationTokenSource(ReceiveTimeout);

            await simulator.SendToAsync(new byte[] { 5 }, SocketFlags.None, hubEndPoint, timeout.Token);

            Assert.Equal(simulatorEndPoint, await unrouted.Task.WaitAsync(timeout.Token));
        }

        private static Socket CreateLoopbackSocket()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }
    }
}
