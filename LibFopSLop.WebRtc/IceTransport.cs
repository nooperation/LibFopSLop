using System.Buffers;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// The single ICE component of a bundled, rtcp-muxed WebRTC connection (RFC 8445). The Second Life voice server is
    /// ice-lite, so this side is always controlling: it sends binding checks with USE-CANDIDATE to the server's UDP
    /// candidates, takes the first validated success as the selected pair, answers the peer's checks and keeps consent
    /// alive (RFC 7675). Datagrams on the selected pair are demultiplexed by first byte (RFC 7983) into DTLS (20-63)
    /// and SRTP/SRTCP (128-191) callbacks, which run on the receive thread and must not block.
    /// </summary>
    public sealed class IceTransport : IDisposable
    {
        /// <summary>llwebrtc.cpp:1563-1575 restricts the port allocator to 60000-60100.</summary>
        public const int MinPort = 60000;
        public const int MaxPort = 60100;

        private static readonly TimeSpan ConsentInterval = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan ConsentTimeout = TimeSpan.FromSeconds(30);

        private readonly Socket _socket;
        private readonly byte[] _localPasswordBytes;
        private readonly ulong _tieBreaker = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
        private readonly CancellationTokenSource _closed = new();
        private readonly TaskCompletionSource<IPEndPoint> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<string, IPEndPoint> _pendingChecks = [];
        private readonly Lock _gate = new();
        private string _remoteUfrag = string.Empty;
        private byte[] _remotePasswordBytes = [];
        private IPEndPoint? _selected;
        private long _lastConsentTicks;
        private Task? _receiveLoop;
        private Task? _checkLoop;

        public IceTransport(string localUfrag, string localPassword)
        {
            LocalUfrag = localUfrag;
            LocalPassword = localPassword;
            _localPasswordBytes = Encoding.UTF8.GetBytes(localPassword);
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            if (OperatingSystem.IsWindows())
            {
                // Without this an ICMP port-unreachable from a dead candidate makes the next receive throw (WSAECONNRESET).
                const int SioUdpConnReset = -1744830452;
                _socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
            }

            _socket.ReceiveBufferSize = 256 * 1024;
            LocalPort = Bind(_socket);
        }

        public string LocalUfrag { get; }
        public string LocalPassword { get; }
        public int LocalPort { get; }

        /// <summary>The validated remote address, once a check succeeded.</summary>
        public IPEndPoint? SelectedRemote => Volatile.Read(ref _selected);

        /// <summary>DTLS records from the selected peer (RFC 7983 first byte 20-63).</summary>
        public Action<ReadOnlyMemory<byte>>? DtlsReceived { get; set; }

        /// <summary>SRTP or SRTCP packets from the selected peer (first byte 128-191).</summary>
        public Action<ReadOnlyMemory<byte>>? RtpReceived { get; set; }

        /// <summary>Milliseconds since the peer last answered a consent check (0 before consent checks start).</summary>
        public long ConsentAgeMs
        {
            get
            {
                var last = Interlocked.Read(ref _lastConsentTicks);
                return last == 0 ? 0 : Environment.TickCount64 - last;
            }
        }

        /// <summary>Raised once when consent expires or the socket fails.</summary>
        public event Action<string>? Failed;

        public long PacketsReceived { get; private set; }
        public long PacketsSent { get; private set; }
        public int ChecksSent { get; private set; }

        private static int Bind(Socket socket)
        {
            var start = RandomNumberGenerator.GetInt32(MinPort, MaxPort + 1);
            for (var attempt = 0; attempt <= MaxPort - MinPort; attempt++)
            {
                var port = MinPort + ((start - MinPort + attempt) % (MaxPort - MinPort + 1));
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Any, port));
                    return port;
                }
                catch (SocketException)
                {
                }
            }

            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            return ((IPEndPoint)socket.LocalEndPoint!).Port;
        }

        /// <summary>Host candidates: every up, non-loopback IPv4 unicast address on the bound port.</summary>
        public IReadOnlyList<IceCandidate> GetHostCandidates()
        {
            var candidates = new List<IceCandidate>();
            var localPreference = 65535;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address.Address))
                    {
                        continue;
                    }

                    var foundation = (candidates.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    candidates.Add(new IceCandidate(foundation, 1, "udp", IceCandidate.ComputePriority(126, localPreference, 1),
                        address.Address.ToString(), LocalPort, "host"));
                    localPreference = Math.Max(0, localPreference - 1);
                }
            }

            return candidates;
        }

        /// <summary>Starts receiving and checking the remote UDP candidates; completes when a pair is validated.</summary>
        public Task<IPEndPoint> ConnectAsync(string remoteUfrag, string remotePassword, IReadOnlyList<IceCandidate> remoteCandidates, CancellationToken token)
        {
            _remoteUfrag = remoteUfrag;
            _remotePasswordBytes = Encoding.UTF8.GetBytes(remotePassword);
            var targets = remoteCandidates
                .Where(candidate => candidate.Protocol == "udp" && candidate.Component == 1 && candidate.Port > 0)
                .OrderByDescending(candidate => candidate.Priority)
                .Select(StunMessage.ToEndPoint)
                .OfType<IPEndPoint>()
                .Where(StunMessage.IsIPv4)
                .Distinct()
                .ToArray();
            if (targets.Length == 0)
            {
                throw new InvalidOperationException("The answer has no IPv4 UDP candidate.");
            }

            _receiveLoop ??= Task.Run(ReceiveLoopAsync);
            _checkLoop ??= Task.Run(() => CheckLoopAsync(targets));
            return _connected.Task.WaitAsync(token);
        }

        private async Task CheckLoopAsync(IPEndPoint[] targets)
        {
            var token = _closed.Token;
            try
            {
                // Pacing per RFC 8445 14.2 (Ta 50 ms), retrying for about 10 s before giving up.
                for (var round = 0; round < 200 && _connected.Task.IsCompleted == false; round++)
                {
                    foreach (var target in targets)
                    {
                        SendCheck(target, useCandidate: true);
                    }

                    await Task.Delay(round < 20 ? 50 : 200, token).ConfigureAwait(false);
                }

                if (_connected.Task.IsCompleted == false)
                {
                    _connected.TrySetException(new TimeoutException("No ICE check succeeded."));
                    return;
                }

                Interlocked.Exchange(ref _lastConsentTicks, Environment.TickCount64);
                while (token.IsCancellationRequested == false)
                {
                    await Task.Delay(ConsentInterval + TimeSpan.FromMilliseconds(Random.Shared.Next(-800, 800)), token).ConfigureAwait(false);
                    if (_selected is { } selected)
                    {
                        SendCheck(selected, useCandidate: true);
                    }

                    if (Environment.TickCount64 - Interlocked.Read(ref _lastConsentTicks) > ConsentTimeout.TotalMilliseconds)
                    {
                        Failed?.Invoke("ConsentExpired");
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void SendCheck(IPEndPoint target, bool useCandidate)
        {
            var request = new StunMessage { Type = StunMessage.BindingRequest }
                .AddString(StunMessage.AttrUsername, _remoteUfrag + ":" + LocalUfrag)
                .AddUInt64(StunMessage.AttrIceControlling, _tieBreaker)
                .AddUInt32(StunMessage.AttrPriority, IceCandidate.ComputePriority(110, 65535, 1));
            if (useCandidate)
            {
                request.Add(StunMessage.AttrUseCandidate, []);
            }

            lock (_gate)
            {
                if (_pendingChecks.Count > 64)
                {
                    _pendingChecks.Clear();
                }

                _pendingChecks[Convert.ToHexString(request.TransactionId)] = target;
            }

            SendTo(request.Encode(_remotePasswordBytes), target);
            ChecksSent++;
        }

        private async Task ReceiveLoopAsync()
        {
            var buffer = ArrayPool<byte>.Shared.Rent(65536);
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);
            try
            {
                while (_closed.IsCancellationRequested == false)
                {
                    SocketReceiveFromResult result;
                    try
                    {
                        result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _closed.Token).ConfigureAwait(false);
                    }
                    catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        continue;
                    }

                    PacketsReceived++;
                    Dispatch(buffer.AsMemory(0, result.ReceivedBytes), (IPEndPoint)result.RemoteEndPoint);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException error)
            {
                Failed?.Invoke("Socket:" + error.SocketErrorCode);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private void Dispatch(ReadOnlyMemory<byte> packet, IPEndPoint from)
        {
            var span = packet.Span;
            if (span.Length == 0)
            {
                return;
            }

            var first = span[0];
            if (first < 4)
            {
                HandleStun(span, from);
                return;
            }

            if (from.Equals(_selected) == false)
            {
                return;
            }

            if (first is >= 20 and <= 63)
            {
                DtlsReceived?.Invoke(packet);
            }
            else if (first is >= 128 and <= 191)
            {
                RtpReceived?.Invoke(packet);
            }
        }

        private void HandleStun(ReadOnlySpan<byte> packet, IPEndPoint from)
        {
            if (StunMessage.Parse(packet) is not { } message)
            {
                return;
            }

            if (message.Type == StunMessage.BindingRequest)
            {
                // A check from the peer: USERNAME is "ourUfrag:theirUfrag", keyed with our password.
                if (message.Username is not { } username
                    || username.StartsWith(LocalUfrag + ":", StringComparison.Ordinal) == false
                    || message.VerifyIntegrity(_localPasswordBytes) == false)
                {
                    return;
                }

                var response = new StunMessage { Type = StunMessage.BindingSuccess, TransactionId = message.TransactionId }
                    .AddXorMappedAddress(from);
                SendTo(response.Encode(_localPasswordBytes), from);
                return;
            }

            if (message.Type == StunMessage.BindingSuccess)
            {
                IPEndPoint? target;
                lock (_gate)
                {
                    var key = Convert.ToHexString(message.TransactionId);
                    if (_pendingChecks.Remove(key, out target) == false)
                    {
                        return;
                    }
                }

                // RFC 8445 7.2.5.2.1: the response must come from the address the check went to.
                if (target.Equals(from) == false || message.VerifyIntegrity(_remotePasswordBytes) == false)
                {
                    return;
                }

                Interlocked.Exchange(ref _lastConsentTicks, Environment.TickCount64);
                if (Interlocked.CompareExchange(ref _selected, from, null) is null)
                {
                    MappedAddress = message.MappedAddress;
                    _connected.TrySetResult(from);
                }
            }
        }

        /// <summary>Our address as the server saw it on the selected pair (server-reflexive or peer-reflexive).</summary>
        public IPEndPoint? MappedAddress { get; private set; }

        /// <summary>Sends to the selected peer; dropped before ICE connects.</summary>
        public void Send(ReadOnlySpan<byte> packet)
        {
            if (Volatile.Read(ref _selected) is { } selected)
            {
                SendTo(packet, selected);
            }
        }

        private void SendTo(ReadOnlySpan<byte> packet, IPEndPoint target)
        {
            try
            {
                _socket.SendTo(packet, SocketFlags.None, target);
                PacketsSent++;
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (_closed.IsCancellationRequested)
            {
                return;
            }

            _closed.Cancel();
            _connected.TrySetCanceled();
            _socket.Dispose();
        }
    }
}
