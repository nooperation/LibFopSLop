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

        public SocketTransport(IPEndPoint endpoint)
        {
            ArgumentNullException.ThrowIfNull(endpoint);

            _socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            try
            {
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
