using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LibFopSLop.WebRtc
{
    /// <summary>The SRTP master keys exported from DTLS (RFC 5764 4.2), from this side's point of view.</summary>
    public sealed record SrtpKeys(ushort Profile, byte[] LocalKey, byte[] LocalSalt, byte[] RemoteKey, byte[] RemoteSalt);

    /// <summary>
    /// A DTLS 1.2 endpoint in the server role (RFC 6347). The Second Life voice server answers <c>setup:active</c>, so it
    /// sends the ClientHello and this side replies. Supported: TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256 on P-256,
    /// extended master secret (RFC 7627), secure renegotiation indication (empty, no renegotiation), use_srtp
    /// (RFC 5764) and a mandatory client certificate checked against the SDP fingerprint (RFC 8827 6.5). No cookie
    /// exchange: the peer was already authenticated by ICE. Our flights are resent when the peer retransmits its flight.
    /// Received records are handled on the caller's (ICE receive) thread.
    /// </summary>
    public sealed class DtlsTransport : IDisposable
    {
        public const ushort SrtpAes128CmSha1_80 = 0x0001;
        public const ushort SrtpAeadAes128Gcm = 0x0007;

        private const byte ContentChangeCipherSpec = 20;
        private const byte ContentAlert = 21;
        private const byte ContentHandshake = 22;
        private const byte ContentApplicationData = 23;

        private const byte HsClientHello = 1;
        private const byte HsServerHello = 2;
        private const byte HsCertificate = 11;
        private const byte HsServerKeyExchange = 12;
        private const byte HsCertificateRequest = 13;
        private const byte HsServerHelloDone = 14;
        private const byte HsCertificateVerify = 15;
        private const byte HsClientKeyExchange = 16;
        private const byte HsFinished = 20;

        private const ushort CipherEcdheEcdsaAes128GcmSha256 = 0xC02B;
        private const ushort Dtls12 = 0xFEFD;
        private const int MaxDatagram = 1200;

        private readonly DtlsIdentity _identity;
        private readonly string _remoteFingerprint;
        private readonly Action<ReadOnlyMemory<byte>> _send;
        private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _gate = new();
        private readonly MemoryStream _transcript = new();
        private readonly Dictionary<int, Fragments> _fragments = [];
        private readonly byte[] _serverRandom = RandomNumberGenerator.GetBytes(32);

        private State _state = State.AwaitClientHello;
        private byte[] _clientRandom = [];
        private bool _extendedMasterSecret;
        private bool _renegotiationInfo;
        private ushort _srtpProfile;
        private int _nextReceiveSeq;
        private int _nextSendSeq;
        private ECDiffieHellman? _ecdh;
        private byte[]? _peerCertificate;
        private byte[] _masterSecret = [];
        private AesGcmCipher? _readCipher;
        private AesGcmCipher? _writeCipher;

        /// <summary>LIBFOPSLOP_PORTABLE_GCM=1 uses the portable AES-GCM even where the platform has one (to check it live).</summary>
        private static readonly bool ForcePortableGcm = Environment.GetEnvironmentVariable("LIBFOPSLOP_PORTABLE_GCM") == "1";

        /// <summary>True once keys are set and the record ciphers run on the platform AES-GCM (false: portable fallback).</summary>
        public bool NativeGcm => _writeCipher?.IsNative == true;
        private byte[] _readSalt = [];
        private byte[] _writeSalt = [];
        private int _readEpoch;
        private ulong _writeSeqEpoch0;
        private ulong _writeSeqEpoch1;
        private ulong _replayTop;
        private ulong _replayMask;
        private bool _replayStarted;
        private List<(byte Type, byte[] Body)> _lastFlight = [];
        private bool _lastFlightEncrypted;
        private bool _closed;

        private enum State
        {
            AwaitClientHello,
            AwaitClientFlight,
            Connected,
            Failed,
        }

        private sealed class Fragments(int length)
        {
            public readonly byte[] Body = new byte[length];
            public readonly bool[] Have = new bool[length];
            public byte Type;
            public int Received;
        }

        public DtlsTransport(DtlsIdentity identity, string remoteFingerprint, Action<ReadOnlyMemory<byte>> send)
        {
            _identity = identity;
            _remoteFingerprint = remoteFingerprint;
            _send = send;
        }

        /// <summary>Completes when the handshake finished and both Finished messages verified.</summary>
        public Task Connected => _connected.Task;

        public SrtpKeys? SrtpKeys { get; private set; }

        /// <summary>Decrypted application data (SCTP packets), raised on the receive thread.</summary>
        public Action<ReadOnlyMemory<byte>>? ApplicationData { get; set; }

        /// <summary>Raised when the peer sends close_notify or a fatal alert.</summary>
        public event Action<string>? Closed;

        public string? FailureReason { get; private set; }

        /// <summary>Feeds one datagram (one or more DTLS records).</summary>
        public void Receive(ReadOnlySpan<byte> datagram)
        {
            // Application data is delivered after the lock is released: the SCTP layer takes its own lock and also calls
            // Send from its timer, so holding ours across the callback would invert the lock order and deadlock.
            List<byte[]>? delivered = null;
            lock (_gate)
            {
                try
                {
                    while (datagram.Length >= 13 && _state != State.Failed)
                    {
                        var type = datagram[0];
                        var epoch = BinaryPrimitives.ReadUInt16BigEndian(datagram[3..]);
                        var sequence = ReadUInt48(datagram[5..]);
                        var length = BinaryPrimitives.ReadUInt16BigEndian(datagram[11..]);
                        if (13 + length > datagram.Length)
                        {
                            break;
                        }

                        var header = datagram[..13];
                        var payload = datagram.Slice(13, length);
                        datagram = datagram[(13 + length)..];
                        if (epoch != _readEpoch)
                        {
                            // A retransmitted epoch-0 client flight after we switched: resend our last flight.
                            if (epoch == 0 && type == ContentHandshake && _readEpoch == 1)
                            {
                                ResendLastFlight();
                            }

                            continue;
                        }

                        byte[] plain;
                        if (epoch == 0)
                        {
                            plain = payload.ToArray();
                        }
                        else
                        {
                            if (ReplayCheck(sequence) == false || Decrypt(header, payload, sequence) is not { } decrypted)
                            {
                                continue;
                            }

                            ReplayAccept(sequence);
                            plain = decrypted;
                        }

                        switch (type)
                        {
                            case ContentHandshake:
                                HandleHandshakeRecord(plain);
                                break;
                            case ContentChangeCipherSpec:
                                if (_state == State.AwaitClientFlight && _readCipher is not null)
                                {
                                    _readEpoch = 1;
                                    _replayStarted = false;
                                }

                                break;
                            case ContentAlert:
                                HandleAlert(plain);
                                break;
                            case ContentApplicationData when _state == State.Connected:
                                (delivered ??= []).Add(plain);
                                break;
                        }
                    }
                }
                catch (DtlsException error)
                {
                    Fail(error.Message, error.Alert);
                }
                catch (CryptographicException error)
                {
                    Fail("Crypto: " + error.Message, 40);
                }
            }

            if (delivered is not null && ApplicationData is { } handler)
            {
                foreach (var packet in delivered)
                {
                    handler(packet);
                }
            }
        }

        /// <summary>Encrypts and sends application data (an SCTP packet).</summary>
        public void Send(ReadOnlySpan<byte> data)
        {
            lock (_gate)
            {
                if (_state != State.Connected || _closed)
                {
                    return;
                }

                _send(EncryptRecord(ContentApplicationData, data));
            }
        }

        private void HandleAlert(byte[] alert)
        {
            if (alert.Length < 2)
            {
                return;
            }

            var reason = alert[1] == 0 ? "close_notify" : "alert " + alert[1];
            if (alert[0] == 2 || alert[1] == 0)
            {
                _state = State.Failed;
                FailureReason ??= "Peer " + reason;
                _connected.TrySetException(new DtlsException("Peer " + reason, 0));
                Closed?.Invoke(reason);
            }
        }

        private void HandleHandshakeRecord(byte[] record)
        {
            var offset = 0;
            while (offset + 12 <= record.Length)
            {
                var type = record[offset];
                var length = ReadUInt24(record.AsSpan(offset + 1));
                var messageSeq = BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(offset + 4));
                var fragmentOffset = ReadUInt24(record.AsSpan(offset + 6));
                var fragmentLength = ReadUInt24(record.AsSpan(offset + 9));
                if (offset + 12 + fragmentLength > record.Length || fragmentOffset + fragmentLength > length || length > 1 << 16)
                {
                    throw new DtlsException("Bad handshake fragment", 50);
                }

                var fragment = record.AsSpan(offset + 12, fragmentLength);
                offset += 12 + fragmentLength;
                if (messageSeq < _nextReceiveSeq)
                {
                    // The peer retransmitted a flight we already processed, so it lost our reply.
                    ResendLastFlight();
                    continue;
                }

                if (_fragments.TryGetValue(messageSeq, out var pending) == false)
                {
                    pending = new Fragments(length) { Type = type };
                    _fragments[messageSeq] = pending;
                }

                for (var index = 0; index < fragmentLength; index++)
                {
                    if (pending.Have[fragmentOffset + index] == false)
                    {
                        pending.Have[fragmentOffset + index] = true;
                        pending.Body[fragmentOffset + index] = fragment[index];
                        pending.Received++;
                    }
                }

                while (_fragments.TryGetValue(_nextReceiveSeq, out var ready) && ready.Received == ready.Body.Length)
                {
                    _fragments.Remove(_nextReceiveSeq);
                    var seq = _nextReceiveSeq++;
                    HandleMessage(ready.Type, seq, ready.Body);
                }
            }
        }

        private void AppendTranscript(byte type, int messageSeq, ReadOnlySpan<byte> body)
        {
            Span<byte> header = stackalloc byte[12];
            header[0] = type;
            WriteUInt24(header[1..], body.Length);
            BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)messageSeq);
            WriteUInt24(header[6..], 0);
            WriteUInt24(header[9..], body.Length);
            _transcript.Write(header);
            _transcript.Write(body);
        }

        private byte[] TranscriptHash() => SHA256.HashData(_transcript.GetBuffer().AsSpan(0, (int)_transcript.Length));

        private void HandleMessage(byte type, int messageSeq, byte[] body)
        {
            switch (_state, type)
            {
                case (State.AwaitClientHello, HsClientHello):
                    AppendTranscript(type, messageSeq, body);
                    HandleClientHello(body);
                    break;
                case (State.AwaitClientFlight, HsCertificate):
                    AppendTranscript(type, messageSeq, body);
                    HandleClientCertificate(body);
                    break;
                case (State.AwaitClientFlight, HsClientKeyExchange):
                    AppendTranscript(type, messageSeq, body);
                    HandleClientKeyExchange(body);
                    break;
                case (State.AwaitClientFlight, HsCertificateVerify):
                    HandleCertificateVerify(body);
                    AppendTranscript(type, messageSeq, body);
                    break;
                case (State.AwaitClientFlight, HsFinished):
                    HandleClientFinished(body);
                    AppendTranscript(type, messageSeq, body);
                    SendServerFinished();
                    break;
                default:
                    throw new DtlsException("Unexpected handshake message " + type + " in " + _state, 10);
            }
        }

        private void HandleClientHello(byte[] body)
        {
            var reader = new Reader(body);
            reader.Skip(2);
            _clientRandom = reader.Bytes(32);
            reader.Skip(reader.Byte());
            reader.Skip(reader.Byte());
            var suites = reader.Bytes(reader.UInt16());
            var offered = false;
            for (var index = 0; index + 1 < suites.Length; index += 2)
            {
                var suite = BinaryPrimitives.ReadUInt16BigEndian(suites.AsSpan(index));
                offered |= suite == CipherEcdheEcdsaAes128GcmSha256;
                _renegotiationInfo |= suite == 0x00FF;
            }

            if (offered == false)
            {
                throw new DtlsException("Peer did not offer ECDHE-ECDSA-AES128-GCM-SHA256", 40);
            }

            reader.Skip(reader.Byte());
            ushort[] profiles = [];
            if (reader.Remaining >= 2)
            {
                var extensions = new Reader(reader.Bytes(reader.UInt16()));
                while (extensions.Remaining >= 4)
                {
                    var extension = extensions.UInt16();
                    var data = new Reader(extensions.Bytes(extensions.UInt16()));
                    switch (extension)
                    {
                        case 0x0017:
                            _extendedMasterSecret = true;
                            break;
                        case 0xFF01:
                            _renegotiationInfo = true;
                            break;
                        case 0x000E:
                            var list = new Reader(data.Bytes(data.UInt16()));
                            var values = new List<ushort>();
                            while (list.Remaining >= 2)
                            {
                                values.Add(list.UInt16());
                            }

                            profiles = [.. values];
                            break;
                    }
                }
            }

            _srtpProfile = profiles.Contains(SrtpAes128CmSha1_80) ? SrtpAes128CmSha1_80
                : throw new DtlsException("Peer offered no supported SRTP profile", 40);

            _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var point = EncodePoint(_ecdh.ExportParameters(false));
            var flight = new List<(byte, byte[])>
            {
                (HsServerHello, BuildServerHello()),
                (HsCertificate, BuildCertificate()),
                (HsServerKeyExchange, BuildServerKeyExchange(point)),
                (HsCertificateRequest, BuildCertificateRequest()),
                (HsServerHelloDone, []),
            };
            SendFlight(flight, encrypted: false);
            _state = State.AwaitClientFlight;
        }

        private byte[] BuildServerHello()
        {
            var writer = new Writer();
            writer.UInt16(Dtls12);
            writer.Bytes(_serverRandom);
            writer.Byte(0);
            writer.UInt16(CipherEcdheEcdsaAes128GcmSha256);
            writer.Byte(0);
            var extensions = new Writer();
            if (_renegotiationInfo)
            {
                extensions.UInt16(0xFF01);
                extensions.UInt16(1);
                extensions.Byte(0);
            }

            if (_extendedMasterSecret)
            {
                extensions.UInt16(0x0017);
                extensions.UInt16(0);
            }

            extensions.UInt16(0x000E);
            extensions.UInt16(5);
            extensions.UInt16(2);
            extensions.UInt16(_srtpProfile);
            extensions.Byte(0);
            extensions.UInt16(0x000B);
            extensions.UInt16(2);
            extensions.Byte(1);
            extensions.Byte(0);
            var extensionBytes = extensions.ToArray();
            writer.UInt16((ushort)extensionBytes.Length);
            writer.Bytes(extensionBytes);
            return writer.ToArray();
        }

        private byte[] BuildCertificate()
        {
            var writer = new Writer();
            writer.UInt24(_identity.Certificate.Length + 3);
            writer.UInt24(_identity.Certificate.Length);
            writer.Bytes(_identity.Certificate);
            return writer.ToArray();
        }

        private byte[] BuildServerKeyExchange(byte[] point)
        {
            var parameters = new Writer();
            parameters.Byte(3);
            parameters.UInt16(0x0017);
            parameters.Byte((byte)point.Length);
            parameters.Bytes(point);
            var paramBytes = parameters.ToArray();
            var signed = new byte[64 + paramBytes.Length];
            _clientRandom.CopyTo(signed, 0);
            _serverRandom.CopyTo(signed, 32);
            paramBytes.CopyTo(signed, 64);
            var signature = _identity.Key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            var writer = new Writer();
            writer.Bytes(paramBytes);
            writer.UInt16(0x0403);
            writer.UInt16((ushort)signature.Length);
            writer.Bytes(signature);
            return writer.ToArray();
        }

        private static byte[] BuildCertificateRequest()
        {
            var writer = new Writer();
            writer.Byte(2);
            writer.Byte(64);
            writer.Byte(1);
            writer.UInt16(6);
            writer.UInt16(0x0403);
            writer.UInt16(0x0804);
            writer.UInt16(0x0401);
            writer.UInt16(0);
            return writer.ToArray();
        }

        private void HandleClientCertificate(byte[] body)
        {
            var reader = new Reader(body);
            var total = reader.UInt24();
            if (total < 3)
            {
                throw new DtlsException("Peer sent no certificate", 42);
            }

            var first = reader.Bytes(reader.UInt24());
            if (DtlsIdentity.MatchesFingerprint(first, _remoteFingerprint) == false)
            {
                throw new DtlsException("Peer certificate does not match the SDP fingerprint", 42);
            }

            _peerCertificate = first;
        }

        private void HandleClientKeyExchange(byte[] body)
        {
            if (_ecdh is null)
            {
                throw new DtlsException("No key exchange state", 80);
            }

            var reader = new Reader(body);
            var point = reader.Bytes(reader.Byte());
            if (point.Length != 65 || point[0] != 4)
            {
                throw new DtlsException("Unsupported client ECDH point", 47);
            }

            using var peer = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point[1..33], Y = point[33..65] },
            });
            var premaster = _ecdh.DeriveRawSecretAgreement(peer.PublicKey);
            var seed = new byte[64];
            if (_extendedMasterSecret)
            {
                _masterSecret = TlsPrf.Compute(premaster, "extended master secret", TranscriptHash(), 48);
            }
            else
            {
                _clientRandom.CopyTo(seed, 0);
                _serverRandom.CopyTo(seed, 32);
                _masterSecret = TlsPrf.Compute(premaster, "master secret", seed, 48);
            }

            CryptographicOperations.ZeroMemory(premaster);
            _serverRandom.CopyTo(seed, 0);
            _clientRandom.CopyTo(seed, 32);
            var keyBlock = TlsPrf.Compute(_masterSecret, "key expansion", seed, 40);
            _readCipher = new AesGcmCipher(keyBlock.AsSpan(0, 16), ForcePortableGcm);
            _writeCipher = new AesGcmCipher(keyBlock.AsSpan(16, 16), ForcePortableGcm);
            _readSalt = keyBlock[32..36];
            _writeSalt = keyBlock[36..40];

            var exportSeed = new byte[64];
            _clientRandom.CopyTo(exportSeed, 0);
            _serverRandom.CopyTo(exportSeed, 32);
            var material = TlsPrf.Compute(_masterSecret, "EXTRACTOR-dtls_srtp", exportSeed, 60);
            // client_key, server_key, client_salt, server_salt; we are the server.
            SrtpKeys = new SrtpKeys(_srtpProfile, material[16..32], material[46..60], material[0..16], material[32..46]);
        }

        private void HandleCertificateVerify(byte[] body)
        {
            if (_peerCertificate is null)
            {
                throw new DtlsException("CertificateVerify without a certificate", 10);
            }

            var reader = new Reader(body);
            var algorithm = reader.UInt16();
            var signature = reader.Bytes(reader.UInt16());
            var data = _transcript.GetBuffer().AsSpan(0, (int)_transcript.Length).ToArray();
            using var certificate = X509CertificateLoader.LoadCertificate(_peerCertificate);
            var valid = algorithm switch
            {
                0x0403 => certificate.GetECDsaPublicKey() is { } ecdsa && Using(ecdsa, key => key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)),
                0x0804 => certificate.GetRSAPublicKey() is { } rsa && Using(rsa, key => key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)),
                0x0401 => certificate.GetRSAPublicKey() is { } rsa && Using(rsa, key => key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)),
                _ => false,
            };
            if (valid == false)
            {
                throw new DtlsException("CertificateVerify signature failed (algorithm 0x" + algorithm.ToString("X4") + ")", 51);
            }
        }

        private static bool Using<T>(T key, Func<T, bool> action) where T : IDisposable
        {
            using (key)
            {
                return action(key);
            }
        }

        private void HandleClientFinished(byte[] body)
        {
            if (_readEpoch != 1)
            {
                throw new DtlsException("Finished before ChangeCipherSpec", 10);
            }

            var expected = TlsPrf.Compute(_masterSecret, "client finished", TranscriptHash(), 12);
            if (CryptographicOperations.FixedTimeEquals(expected, body) == false)
            {
                throw new DtlsException("Client Finished mismatch", 51);
            }
        }

        private void SendServerFinished()
        {
            var verify = TlsPrf.Compute(_masterSecret, "server finished", TranscriptHash(), 12);
            SendFlight([(HsFinished, verify)], encrypted: true);
            _state = State.Connected;
            _ecdh?.Dispose();
            _ecdh = null;
            _connected.TrySetResult();
        }

        private void SendFlight(List<(byte Type, byte[] Body)> flight, bool encrypted)
        {
            var sequenced = new List<(byte, byte[])>(flight.Count);
            foreach (var (type, body) in flight)
            {
                var message = new byte[12 + body.Length];
                message[0] = type;
                WriteUInt24(message.AsSpan(1), body.Length);
                BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), (ushort)_nextSendSeq);
                WriteUInt24(message.AsSpan(9), body.Length);
                body.CopyTo(message, 12);
                AppendTranscript(type, _nextSendSeq, body);
                _nextSendSeq++;
                sequenced.Add((type, message));
            }

            _lastFlight = sequenced;
            _lastFlightEncrypted = encrypted;
            TransmitFlight();
        }

        private void ResendLastFlight()
        {
            if (_lastFlight.Count > 0)
            {
                TransmitFlight();
            }
        }

        private void TransmitFlight()
        {
            var datagram = new MemoryStream();
            void Flush()
            {
                if (datagram.Length > 0)
                {
                    _send(datagram.ToArray());
                    datagram.SetLength(0);
                }
            }

            if (_lastFlightEncrypted)
            {
                datagram.Write(PlainRecord(ContentChangeCipherSpec, [1], 0, _writeSeqEpoch0++));
            }

            foreach (var (_, message) in _lastFlight)
            {
                var record = _lastFlightEncrypted
                    ? EncryptRecord(ContentHandshake, message)
                    : PlainRecord(ContentHandshake, message, 0, _writeSeqEpoch0++);
                if (datagram.Length + record.Length > MaxDatagram)
                {
                    Flush();
                }

                datagram.Write(record);
            }

            Flush();
        }

        private static byte[] PlainRecord(byte type, ReadOnlySpan<byte> payload, ushort epoch, ulong sequence)
        {
            var record = new byte[13 + payload.Length];
            WriteRecordHeader(record, type, epoch, sequence, payload.Length);
            payload.CopyTo(record.AsSpan(13));
            return record;
        }

        private static void WriteRecordHeader(Span<byte> header, byte type, ushort epoch, ulong sequence, int length)
        {
            header[0] = type;
            BinaryPrimitives.WriteUInt16BigEndian(header[1..], Dtls12);
            BinaryPrimitives.WriteUInt16BigEndian(header[3..], epoch);
            WriteUInt48(header[5..], sequence);
            BinaryPrimitives.WriteUInt16BigEndian(header[11..], (ushort)length);
        }

        private byte[] EncryptRecord(byte type, ReadOnlySpan<byte> plain)
        {
            var sequence = _writeSeqEpoch1++;
            var record = new byte[13 + 8 + plain.Length + 16];
            WriteRecordHeader(record, type, 1, sequence, 8 + plain.Length + 16);
            Span<byte> nonce = stackalloc byte[12];
            _writeSalt.CopyTo(nonce);
            BinaryPrimitives.WriteUInt16BigEndian(nonce[4..], 1);
            WriteUInt48(nonce[6..], sequence);
            nonce[4..].CopyTo(record.AsSpan(13, 8));
            Span<byte> aad = stackalloc byte[13];
            BinaryPrimitives.WriteUInt16BigEndian(aad, 1);
            WriteUInt48(aad[2..], sequence);
            aad[8] = type;
            BinaryPrimitives.WriteUInt16BigEndian(aad[9..], Dtls12);
            BinaryPrimitives.WriteUInt16BigEndian(aad[11..], (ushort)plain.Length);
            _writeCipher!.Encrypt(nonce, plain, record.AsSpan(21, plain.Length), record.AsSpan(21 + plain.Length, 16), aad);
            return record;
        }

        private byte[]? Decrypt(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload, ulong sequence)
        {
            if (_readCipher is null || payload.Length < 24)
            {
                return null;
            }

            Span<byte> nonce = stackalloc byte[12];
            _readSalt.CopyTo(nonce);
            payload[..8].CopyTo(nonce[4..]);
            var plainLength = payload.Length - 24;
            Span<byte> aad = stackalloc byte[13];
            header[3..11].CopyTo(aad);
            aad[8] = header[0];
            BinaryPrimitives.WriteUInt16BigEndian(aad[9..], Dtls12);
            BinaryPrimitives.WriteUInt16BigEndian(aad[11..], (ushort)plainLength);
            var plain = new byte[plainLength];
            try
            {
                _readCipher.Decrypt(nonce, payload.Slice(8, plainLength), payload[^16..], plain, aad);
            }
            catch (AuthenticationTagMismatchException)
            {
                return null;
            }

            return plain;
        }

        private bool ReplayCheck(ulong sequence)
        {
            if (_replayStarted == false || sequence > _replayTop)
            {
                return true;
            }

            var age = _replayTop - sequence;
            return age < 64 && (_replayMask & (1UL << (int)age)) == 0;
        }

        private void ReplayAccept(ulong sequence)
        {
            if (_replayStarted == false)
            {
                _replayStarted = true;
                _replayTop = sequence;
                _replayMask = 1;
                return;
            }

            if (sequence > _replayTop)
            {
                var shift = sequence - _replayTop;
                _replayMask = shift >= 64 ? 1 : (_replayMask << (int)shift) | 1;
                _replayTop = sequence;
            }
            else
            {
                _replayMask |= 1UL << (int)(_replayTop - sequence);
            }
        }

        private void Fail(string reason, byte alert)
        {
            if (_state == State.Failed)
            {
                return;
            }

            _state = State.Failed;
            FailureReason = reason;
            if (alert != 0)
            {
                try
                {
                    byte[] body = [2, alert];
                    _send(_writeCipher is not null && _readEpoch == 1 ? EncryptRecord(ContentAlert, body) : PlainRecord(ContentAlert, body, 0, _writeSeqEpoch0++));
                }
                catch (CryptographicException)
                {
                }
            }

            _connected.TrySetException(new DtlsException(reason, alert));
            Closed?.Invoke(reason);
        }

        private static byte[] EncodePoint(ECParameters parameters)
        {
            var point = new byte[65];
            point[0] = 4;
            parameters.Q.X!.CopyTo(point, 1);
            parameters.Q.Y!.CopyTo(point, 33);
            return point;
        }

        private static int ReadUInt24(ReadOnlySpan<byte> data) => (data[0] << 16) | (data[1] << 8) | data[2];

        private static void WriteUInt24(Span<byte> data, int value)
        {
            data[0] = (byte)(value >> 16);
            data[1] = (byte)(value >> 8);
            data[2] = (byte)value;
        }

        private static ulong ReadUInt48(ReadOnlySpan<byte> data) => ((ulong)BinaryPrimitives.ReadUInt16BigEndian(data) << 32) | BinaryPrimitives.ReadUInt32BigEndian(data[2..]);

        private static void WriteUInt48(Span<byte> data, ulong value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)(value >> 32));
            BinaryPrimitives.WriteUInt32BigEndian(data[2..], (uint)value);
        }

        /// <summary>Sends close_notify and stops accepting records.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                _closed = true;
                if (_state == State.Connected)
                {
                    try
                    {
                        _send(EncryptRecord(ContentAlert, [1, 0]));
                    }
                    catch (CryptographicException)
                    {
                    }
                }

                _state = State.Failed;
                _readCipher?.Dispose();
                _writeCipher?.Dispose();
                _ecdh?.Dispose();
            }
        }

        private ref struct Reader(ReadOnlySpan<byte> data)
        {
            private readonly ReadOnlySpan<byte> _data = data;
            private int _offset;

            public readonly int Remaining => _data.Length - _offset;

            private readonly void Need(int count)
            {
                if (count < 0 || _offset + count > _data.Length)
                {
                    throw new DtlsException("Truncated handshake message", 50);
                }
            }

            public byte Byte()
            {
                Need(1);
                return _data[_offset++];
            }

            public ushort UInt16()
            {
                Need(2);
                var value = BinaryPrimitives.ReadUInt16BigEndian(_data[_offset..]);
                _offset += 2;
                return value;
            }

            public int UInt24()
            {
                Need(3);
                var value = ReadUInt24(_data[_offset..]);
                _offset += 3;
                return value;
            }

            public byte[] Bytes(int count)
            {
                Need(count);
                var value = _data.Slice(_offset, count).ToArray();
                _offset += count;
                return value;
            }

            public void Skip(int count)
            {
                Need(count);
                _offset += count;
            }
        }

        private sealed class Writer
        {
            private readonly MemoryStream _stream = new();

            public void Byte(byte value) => _stream.WriteByte(value);

            public void UInt16(ushort value)
            {
                Span<byte> bytes = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
                _stream.Write(bytes);
            }

            public void UInt24(int value)
            {
                Span<byte> bytes = stackalloc byte[3];
                WriteUInt24(bytes, value);
                _stream.Write(bytes);
            }

            public void Bytes(ReadOnlySpan<byte> value) => _stream.Write(value);

            public byte[] ToArray() => _stream.ToArray();
        }
    }

    public sealed class DtlsException(string message, byte alert) : Exception(message)
    {
        /// <summary>The TLS alert description sent to the peer (0 when none was sent).</summary>
        public byte Alert { get; } = alert;
    }
}
