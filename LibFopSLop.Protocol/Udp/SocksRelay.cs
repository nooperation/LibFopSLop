using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Protocol.Udp
{
    /// <summary>A SOCKS 5 proxy. Without a user name it is asked for no authentication.</summary>
    public sealed record SocksProxy(string Host, int Port, string UserName = "", string Password = "")
    {
        // The password must not end up in a log
        public override string ToString() => $"{Host}:{Port}";
    }

    /// <summary>
    /// The UDP side of a SOCKS 5 proxy (RFC 1928, RFC 1929; LLProxy::proxyHandshake, llproxy.cpp:87). Datagrams go to
    /// <see cref="EndPoint"/> behind a header with the real address, for as long as the control connection stays open.
    /// </summary>
    public sealed class SocksRelay : IDisposable
    {
        /// <summary>The header before each datagram: reserved, fragment, address type, IPv4 address, port.</summary>
        public const int HeaderLength = 10;

        private const byte Version = 5;
        private const byte NoAuthentication = 0;
        private const byte PasswordAuthentication = 2;
        private const byte UdpAssociate = 3;
        private const byte AddressIPv4 = 1;
        private const byte AddressName = 3;
        private const byte AddressIPv6 = 4;
        private const int LongestCredential = 255;
        private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(15);

        private readonly TcpClient _control;

        private SocksRelay(TcpClient control, IPEndPoint endPoint)
        {
            _control = control;
            EndPoint = endPoint;
        }

        public IPEndPoint EndPoint { get; }

        /// <summary>Asks the proxy to pass on datagrams. Throws a <see cref="GridException"/> that says why it does not.</summary>
        public static async Task<SocksRelay> ConnectAsync(SocksProxy proxy, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(proxy);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(s_timeout);
            var control = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                await control.ConnectAsync(proxy.Host, proxy.Port, deadline.Token).ConfigureAwait(false);
                var stream = control.GetStream();
                await AuthenticateAsync(stream, proxy, deadline.Token).ConfigureAwait(false);
                var port = await AssociateAsync(stream, deadline.Token).ConfigureAwait(false);
                // Many proxies answer with an address that only they can use, so the official viewer takes just the port
                return new SocksRelay(control, new IPEndPoint(((IPEndPoint)control.Client.RemoteEndPoint!).Address, port));
            }
            catch (Exception exception)
            {
                control.Dispose();
                token.ThrowIfCancellationRequested();
                throw exception switch
                {
                    GridException => exception,
                    OperationCanceledException => Refuse("It did not answer in time."),
                    EndOfStreamException => Refuse("It closed the connection. It may not be a SOCKS 5 proxy."),
                    _ => Refuse(exception.Message),
                };
            }
        }

        /// <summary>Puts the header for <paramref name="target"/> before a datagram.</summary>
        public static byte[] Wrap(ReadOnlySpan<byte> datagram, IPEndPoint target)
        {
            ArgumentNullException.ThrowIfNull(target);
            var packet = new byte[HeaderLength + datagram.Length];
            packet[3] = AddressIPv4;
            target.Address.TryWriteBytes(packet.AsSpan(4), out _);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), (ushort)target.Port);
            datagram.CopyTo(packet.AsSpan(HeaderLength));
            return packet;
        }

        /// <summary>Reads who sent a passed-on datagram; the datagram follows the header.</summary>
        public static bool TryReadHeader(ReadOnlySpan<byte> packet, out IPEndPoint source)
        {
            source = null!;
            // Parts of a split datagram are not put together, which RFC 1928 allows
            if (packet.Length <= HeaderLength || packet[2] != 0 || packet[3] != AddressIPv4)
            {
                return false;
            }

            source = new IPEndPoint(new IPAddress(packet.Slice(4, 4)), BinaryPrimitives.ReadUInt16BigEndian(packet[8..]));
            return true;
        }

        public void Dispose() => _control.Dispose();

        private static async Task AuthenticateAsync(NetworkStream stream, SocksProxy proxy, CancellationToken token)
        {
            var method = proxy.UserName.Length > 0 ? PasswordAuthentication : NoAuthentication;
            await stream.WriteAsync(new byte[] { Version, 1, method }, token).ConfigureAwait(false);
            var answer = await ReadAsync(stream, 2, token).ConfigureAwait(false);
            if (answer[0] != Version)
            {
                throw Refuse("It is not a SOCKS 5 proxy.");
            }

            if (answer[1] != method)
            {
                throw Refuse(method == NoAuthentication ? "It wants a user name and password." : "It does not take a user name and password.");
            }

            if (method == NoAuthentication)
            {
                return;
            }

            var name = Encoding.UTF8.GetBytes(proxy.UserName);
            var password = Encoding.UTF8.GetBytes(proxy.Password);
            if (name.Length > LongestCredential || password.Length > LongestCredential)
            {
                throw Refuse("The user name or password is too long.");
            }

            byte[] request = [1, (byte)name.Length, .. name, (byte)password.Length, .. password];
            await stream.WriteAsync(request, token).ConfigureAwait(false);
            if ((await ReadAsync(stream, 2, token).ConfigureAwait(false))[1] != 0)
            {
                throw Refuse("It does not accept the user name or password.");
            }
        }

        private static async Task<int> AssociateAsync(NetworkStream stream, CancellationToken token)
        {
            // The port these datagrams come from is not known to match what the proxy sees, so it is left open
            await stream.WriteAsync(new byte[] { Version, UdpAssociate, 0, AddressIPv4, 0, 0, 0, 0, 0, 0 }, token).ConfigureAwait(false);
            var answer = await ReadAsync(stream, 4, token).ConfigureAwait(false);
            if (answer[1] != 0)
            {
                throw Refuse(answer[1] == 7 ? "It passes on web traffic only, not the UDP that Second Life needs." : $"It refused to pass on UDP (answer {answer[1]}).");
            }

            var addressLength = answer[3] switch
            {
                AddressIPv4 => 4,
                AddressIPv6 => 16,
                AddressName => (await ReadAsync(stream, 1, token).ConfigureAwait(false))[0],
                _ => throw Refuse("Its answer cannot be read."),
            };
            var rest = await ReadAsync(stream, addressLength + 2, token).ConfigureAwait(false);
            return BinaryPrimitives.ReadUInt16BigEndian(rest.AsSpan(addressLength));
        }

        private static async Task<byte[]> ReadAsync(NetworkStream stream, int length, CancellationToken token)
        {
            var buffer = new byte[length];
            await stream.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
            return buffer;
        }

        private static GridException Refuse(string reason) => new(GridErrorCode.ProxyFailure) { ServerMessage = reason };
    }
}
