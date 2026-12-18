using System.Net;
using System.Net.Sockets;

namespace LibFopSLop.Protocol.Udp
{
    public interface IDatagramTransport : IDisposable
    {
        ValueTask SendAsync(byte[] datagram, CancellationToken ct);
        ValueTask<byte[]> ReceiveAsync(CancellationToken ct);
    }

    public sealed class SocketTransport : IDatagramTransport
    {
        // Receive whole UDP datagrams so the codec can reject oversized packets without seeing a truncated prefix.
        private const int ReceiveBufferSize = 65_535;

        private readonly Socket _socket;

        /// <summary>
        /// The official viewer's socket buffers (SO_RCVBUF 800000, SO_SNDBUF 200000; llmessage/net.cpp:79-80,277-283).
        /// The OS default receive buffer is far smaller and overflows during the region's login object burst, which
        /// shows up as lost packets.
        /// </summary>
        internal static void ApplyViewerBufferSizes(Socket socket)
        {
            socket.ReceiveBufferSize = 800_000;
            socket.SendBufferSize = 200_000;
        }

        public SocketTransport(IPEndPoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);

            _socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                ApplyViewerBufferSizes(_socket);
                _socket.Connect(endpoint);
            }
            catch
            {
                _socket.Dispose();
                throw;
            }
        }

        public async ValueTask SendAsync(byte[] datagram, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(datagram);

            var sent = await _socket.SendAsync(datagram.AsMemory(), SocketFlags.None, ct).ConfigureAwait(false);
            if (sent != datagram.Length)
            {
                throw new IOException("The UDP socket did not send the whole datagram.");
            }
        }

        public async ValueTask<byte[]> ReceiveAsync(CancellationToken ct)
        {
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(ReceiveBufferSize);
            // Only the received prefix can hold datagram bytes, so clear just that instead of the whole 64 KiB rental per
            // packet. A failed or cancelled receive still clears everything it might have used.
            var written = ReceiveBufferSize;
            try
            {
                var length = await _socket.ReceiveAsync(buffer.AsMemory(0, ReceiveBufferSize), SocketFlags.None, ct)
                    .ConfigureAwait(false);
                written = length;
                return buffer.AsSpan(0, length).ToArray();
            }
            finally
            {
                buffer.AsSpan(0, written).Clear();
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public void Dispose()
        {
            _socket.Dispose();
        }
    }
}
