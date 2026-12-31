using System.Buffers.Binary;
using System.Security.Cryptography;

namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// SRTP and SRTCP with AES_CM_128_HMAC_SHA1_80 (RFC 3711), one direction per instance: build one from the local
    /// keys to protect what we send and one from the remote keys to unprotect what we receive. The key derivation rate
    /// is zero, as in DTLS-SRTP. Receive state (rollover counter, highest sequence, replay window) is kept per SSRC.
    /// Not thread-safe: the receive context is used on the ICE thread, the send context under the caller's lock.
    /// </summary>
    public sealed class SrtpContext : IDisposable
    {
        public const int AuthTagLength = 10;

        // Kept from packet to packet: EncryptEcb makes a cipher for each call, which on Android costs more than all the rest
        private readonly ICryptoTransform _rtpCipher;
        private readonly ICryptoTransform _rtcpCipher;
        private readonly byte[] _rtpSalt;
        private readonly byte[] _rtcpSalt;
        private readonly IncrementalHash _rtpAuth;
        private readonly IncrementalHash _rtcpAuth;
        private readonly Dictionary<uint, StreamState> _streams = [];
        private byte[] _keystream = new byte[256];
        private byte[] _counters = new byte[256];
        private uint _rtcpSendIndex;

        private sealed class StreamState
        {
            public uint Roc;
            public ushort HighestSeq;
            public bool Started;
            public ulong ReplayMask;
            public ulong ReplayTop;
            public uint RtcpTop;
            public ulong RtcpMask;
            public bool RtcpStarted;
        }

        public SrtpContext(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> masterSalt)
        {
            if (masterKey.Length != 16 || masterSalt.Length != 14)
            {
                throw new ArgumentException("AES_CM_128 needs a 16-byte key and a 14-byte salt.");
            }

            using var master = Aes.Create();
            master.Key = masterKey.ToArray();
            _rtpCipher = CreateBlockCipher(Derive(master, masterSalt, 0, 16));
            _rtpAuth = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, Derive(master, masterSalt, 1, 20));
            _rtpSalt = Derive(master, masterSalt, 2, 14);
            _rtcpCipher = CreateBlockCipher(Derive(master, masterSalt, 3, 16));
            _rtcpAuth = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, Derive(master, masterSalt, 4, 20));
            _rtcpSalt = Derive(master, masterSalt, 5, 14);
        }

        /// <summary>AES on whole blocks, one independent of the other: each call goes on where the last one ended.</summary>
        internal static ICryptoTransform CreateBlockCipher(byte[] key)
        {
            using var aes = Aes.Create();
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            return aes.CreateEncryptor(key, null);
        }

        /// <summary>RFC 3711 4.3.1 with kdr 0: x = master_salt XOR (label at byte 7), keystream from IV x||0000.</summary>
        internal static byte[] Derive(Aes master, ReadOnlySpan<byte> masterSalt, byte label, int length)
        {
            var counters = new byte[(length + 15) & ~15];
            for (var block = 0; block < counters.Length / 16; block++)
            {
                var iv = counters.AsSpan(block * 16, 16);
                masterSalt.CopyTo(iv);
                iv[7] ^= label;
                BinaryPrimitives.WriteUInt16BigEndian(iv[14..], (ushort)block);
            }

            return master.EncryptEcb(counters, PaddingMode.None)[..length];
        }

        /// <summary>True when a 128-191 packet is RTCP (RFC 5761 4: payload types 192-223 in the second byte).</summary>
        public static bool IsRtcp(ReadOnlySpan<byte> packet) => packet.Length >= 2 && packet[1] is >= 192 and <= 223;

        /// <summary>AES-CM keystream XOR: IV = salt XOR (ssrc at bytes 4..8) XOR (index at bytes 8..14).</summary>
        private void ApplyKeystream(ICryptoTransform cipher, byte[] salt, uint ssrc, ulong index, Span<byte> data)
        {
            var blocks = (data.Length + 15) / 16;
            if (_counters.Length < blocks * 16)
            {
                _counters = new byte[blocks * 16 * 2];
                _keystream = new byte[blocks * 16 * 2];
            }

            Span<byte> iv = stackalloc byte[16];
            salt.CopyTo(iv);
            iv[14] = 0;
            iv[15] = 0;
            iv[4] ^= (byte)(ssrc >> 24);
            iv[5] ^= (byte)(ssrc >> 16);
            iv[6] ^= (byte)(ssrc >> 8);
            iv[7] ^= (byte)ssrc;
            for (var bit = 0; bit < 6; bit++)
            {
                iv[13 - bit] ^= (byte)(index >> (8 * bit));
            }

            for (var block = 0; block < blocks; block++)
            {
                var counter = _counters.AsSpan(block * 16, 16);
                iv.CopyTo(counter);
                BinaryPrimitives.WriteUInt16BigEndian(counter[14..], (ushort)block);
            }

            var length = blocks * 16;
            if (length > 0)
            {
                cipher.TransformBlock(_counters, 0, length, _keystream, 0);
            }

            for (var index2 = 0; index2 < data.Length; index2++)
            {
                data[index2] ^= _keystream[index2];
            }
        }

        private static int RtpHeaderLength(ReadOnlySpan<byte> packet)
        {
            if (packet.Length < 12 || (packet[0] >> 6) != 2)
            {
                return -1;
            }

            var length = 12 + (4 * (packet[0] & 0x0F));
            if ((packet[0] & 0x10) != 0)
            {
                if (packet.Length < length + 4)
                {
                    return -1;
                }

                length += 4 + (4 * BinaryPrimitives.ReadUInt16BigEndian(packet[(length + 2)..]));
            }

            return length <= packet.Length ? length : -1;
        }

        /// <summary>Protects an RTP packet: returns header + encrypted payload + 10-byte tag.</summary>
        public byte[] ProtectRtp(ReadOnlySpan<byte> rtp)
        {
            var output = new byte[rtp.Length + AuthTagLength];
            ProtectRtp(rtp, output);
            return output;
        }

        /// <summary>Encrypts and authenticates <paramref name="rtp"/> into <paramref name="output"/> (rtp length + 10 bytes); returns the SRTP length.</summary>
        public int ProtectRtp(ReadOnlySpan<byte> rtp, Span<byte> output)
        {
            var header = RtpHeaderLength(rtp);
            if (header < 0)
            {
                throw new ArgumentException("Not an RTP packet.");
            }

            var ssrc = BinaryPrimitives.ReadUInt32BigEndian(rtp[8..]);
            var seq = BinaryPrimitives.ReadUInt16BigEndian(rtp[2..]);
            var state = GetStream(ssrc);
            if (state.Started && seq < state.HighestSeq && state.HighestSeq - seq > 32768)
            {
                state.Roc++;
            }

            state.Started = true;
            state.HighestSeq = seq;
            rtp.CopyTo(output);
            ApplyKeystream(_rtpCipher, _rtpSalt, ssrc, ((ulong)state.Roc << 16) | seq, output.Slice(header, rtp.Length - header));
            WriteRtpTag(output[..rtp.Length], state.Roc, output.Slice(rtp.Length, AuthTagLength));
            return rtp.Length + AuthTagLength;
        }

        private void WriteRtpTag(ReadOnlySpan<byte> authenticated, uint roc, Span<byte> tag)
        {
            Span<byte> rocBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(rocBytes, roc);
            _rtpAuth.AppendData(authenticated);
            _rtpAuth.AppendData(rocBytes);
            Span<byte> mac = stackalloc byte[20];
            _rtpAuth.GetHashAndReset(mac);
            mac[..AuthTagLength].CopyTo(tag);
        }

        /// <summary>Verifies and decrypts an SRTP packet; returns the plain RTP packet or null (bad tag, replay, malformed).</summary>
        public byte[]? UnprotectRtp(ReadOnlySpan<byte> srtp)
        {
            if (srtp.Length < 12 + AuthTagLength)
            {
                return null;
            }

            var body = srtp[..^AuthTagLength];
            var header = RtpHeaderLength(body);
            if (header < 0)
            {
                return null;
            }

            var ssrc = BinaryPrimitives.ReadUInt32BigEndian(body[8..]);
            var seq = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
            var state = GetStream(ssrc);
            // RFC 3711 3.3.1 / Appendix A: estimate the packet's ROC from the highest sequence seen.
            var roc = state.Roc;
            if (state.Started)
            {
                if (state.HighestSeq < 32768)
                {
                    if (seq - state.HighestSeq > 32768)
                    {
                        roc = state.Roc - 1;
                    }
                }
                else if (state.HighestSeq - 32768 > seq)
                {
                    roc = state.Roc + 1;
                }
            }

            var index = ((ulong)roc << 16) | seq;
            if (state.Started && IsReplay(index, state.ReplayTop, state.ReplayMask))
            {
                return null;
            }

            Span<byte> tag = stackalloc byte[AuthTagLength];
            WriteRtpTag(body, roc, tag);
            if (CryptographicOperations.FixedTimeEquals(tag, srtp[^AuthTagLength..]) == false)
            {
                return null;
            }

            var plain = body.ToArray();
            ApplyKeystream(_rtpCipher, _rtpSalt, ssrc, index, plain.AsSpan(header));
            if (state.Started == false || index > state.ReplayTop)
            {
                var shift = state.Started ? index - state.ReplayTop : 64;
                state.ReplayMask = shift >= 64 ? 1 : (state.ReplayMask << (int)shift) | 1;
                state.ReplayTop = index;
                state.Roc = roc;
                state.HighestSeq = seq;
                state.Started = true;
            }
            else
            {
                state.ReplayMask |= 1UL << (int)(state.ReplayTop - index);
            }

            return plain;
        }

        private static bool IsReplay(ulong index, ulong top, ulong mask)
        {
            if (index > top)
            {
                return false;
            }

            var age = top - index;
            return age >= 64 || (mask & (1UL << (int)age)) != 0;
        }

        /// <summary>Protects an RTCP compound packet: encrypts after the first 8 bytes, appends E|index and the tag.</summary>
        public byte[] ProtectRtcp(ReadOnlySpan<byte> rtcp)
        {
            if (rtcp.Length < 8)
            {
                throw new ArgumentException("Not an RTCP packet.");
            }

            var ssrc = BinaryPrimitives.ReadUInt32BigEndian(rtcp[4..]);
            var index = _rtcpSendIndex++ & 0x7FFFFFFF;
            var output = new byte[rtcp.Length + 4 + AuthTagLength];
            rtcp.CopyTo(output);
            ApplyKeystream(_rtcpCipher, _rtcpSalt, ssrc, index, output.AsSpan(8, rtcp.Length - 8));
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(rtcp.Length), 0x80000000 | index);
            _rtcpAuth.AppendData(output.AsSpan(0, rtcp.Length + 4));
            Span<byte> mac = stackalloc byte[20];
            _rtcpAuth.GetHashAndReset(mac);
            mac[..AuthTagLength].CopyTo(output.AsSpan(rtcp.Length + 4));
            return output;
        }

        /// <summary>Verifies and decrypts an SRTCP packet; null on failure.</summary>
        public byte[]? UnprotectRtcp(ReadOnlySpan<byte> srtcp)
        {
            if (srtcp.Length < 8 + 4 + AuthTagLength)
            {
                return null;
            }

            var authenticated = srtcp[..^AuthTagLength];
            _rtcpAuth.AppendData(authenticated);
            Span<byte> mac = stackalloc byte[20];
            _rtcpAuth.GetHashAndReset(mac);
            if (CryptographicOperations.FixedTimeEquals(mac[..AuthTagLength], srtcp[^AuthTagLength..]) == false)
            {
                return null;
            }

            var word = BinaryPrimitives.ReadUInt32BigEndian(authenticated[^4..]);
            var index = word & 0x7FFFFFFF;
            var ssrc = BinaryPrimitives.ReadUInt32BigEndian(srtcp[4..]);
            var state = GetStream(ssrc);
            if (state.RtcpStarted && IsReplay(index, state.RtcpTop, state.RtcpMask))
            {
                return null;
            }

            if (state.RtcpStarted == false || index > state.RtcpTop)
            {
                var shift = state.RtcpStarted ? index - state.RtcpTop : 64;
                state.RtcpMask = shift >= 64 ? 1 : (state.RtcpMask << (int)shift) | 1;
                state.RtcpTop = index;
                state.RtcpStarted = true;
            }
            else
            {
                state.RtcpMask |= 1UL << (int)(state.RtcpTop - index);
            }

            var plain = authenticated[..^4].ToArray();
            if ((word & 0x80000000) != 0)
            {
                ApplyKeystream(_rtcpCipher, _rtcpSalt, ssrc, index, plain.AsSpan(8));
            }

            return plain;
        }

        private StreamState GetStream(uint ssrc)
        {
            if (_streams.TryGetValue(ssrc, out var state) == false)
            {
                state = new StreamState();
                _streams[ssrc] = state;
            }

            return state;
        }

        public void Dispose()
        {
            _rtpCipher.Dispose();
            _rtcpCipher.Dispose();
            _rtpAuth.Dispose();
            _rtcpAuth.Dispose();
        }
    }
}
