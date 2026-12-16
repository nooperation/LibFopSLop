using System.Net;
using System.Net.Sockets;

namespace LibFopSLop.Protocol.Udp
{
    /// <summary>
    /// Maps the raw source address of a received datagram to one shared <see cref="IPEndPoint"/> per distinct address,
    /// so a receive loop using the <see cref="SocketAddress"/> receive overload allocates nothing for known senders.
    /// Not thread-safe: owned by a single receive loop.
    /// </summary>
    internal sealed class SocketAddressEndPointCache
    {
        /// <summary>
        /// Distinct senders kept before the cache starts over. An agent talks to a handful of simulators; the bound only
        /// stops stray or spoofed sources from growing the cache without limit.
        /// </summary>
        internal const int DefaultCapacity = 256;

        private static readonly IPEndPoint IPv4Template = new(IPAddress.Any, 0);
        private static readonly IPEndPoint IPv6Template = new(IPAddress.IPv6Any, 0);

        private readonly Dictionary<SocketAddress, IPEndPoint> _endpoints = new();
        private readonly int _capacity;

        public SocketAddressEndPointCache(int capacity = DefaultCapacity)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
            _capacity = capacity;
        }

        public int Count => _endpoints.Count;

        /// <summary>
        /// Returns the cached endpoint for <paramref name="address"/>, creating it on first sight. The address itself is
        /// never stored (the caller reuses it for the next receive); a copy of its bytes becomes the key.
        /// </summary>
        public IPEndPoint Resolve(SocketAddress address)
        {
            ArgumentNullException.ThrowIfNull(address);
            if (_endpoints.TryGetValue(address, out var endpoint) == true)
            {
                return endpoint;
            }

            var template = address.Family == AddressFamily.InterNetworkV6 ? IPv6Template : IPv4Template;
            endpoint = (IPEndPoint)template.Create(address);
            var key = new SocketAddress(address.Family, address.Size);
            address.Buffer.CopyTo(key.Buffer);
            if (_endpoints.Count >= _capacity)
            {
                _endpoints.Clear();
            }

            _endpoints[key] = endpoint;
            return endpoint;
        }
    }
}
