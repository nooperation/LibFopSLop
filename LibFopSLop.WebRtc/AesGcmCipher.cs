using System.Buffers.Binary;
using System.Security.Cryptography;

namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// AES-128-GCM with a 96-bit nonce and 128-bit tag for DTLS records. Uses the platform <see cref="AesGcm"/> where
    /// <see cref="AesGcm.IsSupported"/> (desktop), and otherwise a portable implementation (NIST SP 800-38D) built on
    /// AES-ECB, which every runtime has, and a constant-time bitwise GHASH. Record traffic on the voice data channel is a
    /// few small JSON messages per second, so the portable path's speed is not a concern. Not thread safe.
    /// </summary>
    public sealed class AesGcmCipher : IDisposable
    {
        public const int NonceSize = 12;
        public const int TagSize = 16;

        private readonly AesGcm? _native;
        private readonly Aes? _aes;
        private readonly ulong _hHigh;
        private readonly ulong _hLow;
        private byte[] _counters = new byte[256];
        private byte[] _keystream = new byte[256];

        /// <param name="forcePortable">Use the portable path even where AesGcm is supported (tests).</param>
        public AesGcmCipher(ReadOnlySpan<byte> key, bool forcePortable = false)
        {
            if (key.Length != 16)
            {
                throw new ArgumentException("AES-128 needs a 16-byte key.", nameof(key));
            }

            if (!forcePortable && AesGcm.IsSupported)
            {
                _native = new AesGcm(key, TagSize);
                return;
            }

            _aes = Aes.Create();
            _aes.Key = key.ToArray();
            Span<byte> h = stackalloc byte[16];
            Span<byte> zero = stackalloc byte[16];
            zero.Clear();
            _aes.EncryptEcb(zero, h, PaddingMode.None);
            _hHigh = BinaryPrimitives.ReadUInt64BigEndian(h);
            _hLow = BinaryPrimitives.ReadUInt64BigEndian(h[8..]);
        }

        /// <summary>True when the platform implementation is in use.</summary>
        public bool IsNative => _native is not null;

        public void Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag, ReadOnlySpan<byte> associatedData)
        {
            if (_native is not null)
            {
                _native.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
                return;
            }

            Check(nonce, plaintext.Length, ciphertext.Length, tag.Length);
            Ctr(nonce, plaintext, ciphertext);
            ComputeTag(nonce, associatedData, ciphertext[..plaintext.Length], tag);
        }

        /// <summary>Decrypts and verifies; throws <see cref="AuthenticationTagMismatchException"/> (plaintext cleared) on a bad tag.</summary>
        public void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, Span<byte> plaintext, ReadOnlySpan<byte> associatedData)
        {
            if (_native is not null)
            {
                _native.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
                return;
            }

            Check(nonce, ciphertext.Length, plaintext.Length, tag.Length);
            Span<byte> expected = stackalloc byte[TagSize];
            ComputeTag(nonce, associatedData, ciphertext, expected);
            if (!CryptographicOperations.FixedTimeEquals(expected, tag))
            {
                plaintext[..ciphertext.Length].Clear();
                throw new AuthenticationTagMismatchException();
            }

            Ctr(nonce, ciphertext, plaintext);
        }

        public void Dispose()
        {
            _native?.Dispose();
            _aes?.Dispose();
        }

        private static void Check(ReadOnlySpan<byte> nonce, int input, int output, int tag)
        {
            if (nonce.Length != NonceSize || tag != TagSize || output < input)
            {
                throw new ArgumentException("GCM needs a 12-byte nonce, a 16-byte tag and an output at least as long as the input.");
            }
        }

        /// <summary>GCTR from inc32(J0): keystream blocks E(J0 + 1 + i), J0 = nonce || 0x00000001.</summary>
        private void Ctr(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> input, Span<byte> output)
        {
            var blocks = (input.Length + 15) / 16;
            var bytes = blocks * 16;
            if (_counters.Length < bytes)
            {
                _counters = new byte[bytes * 2];
                _keystream = new byte[bytes * 2];
            }

            for (var block = 0; block < blocks; block++)
            {
                var counter = _counters.AsSpan(block * 16, 16);
                nonce.CopyTo(counter);
                BinaryPrimitives.WriteUInt32BigEndian(counter[12..], (uint)(block + 2));
            }

            _aes!.EncryptEcb(_counters.AsSpan(0, bytes), _keystream.AsSpan(0, bytes), PaddingMode.None);
            for (var i = 0; i < input.Length; i++)
            {
                output[i] = (byte)(input[i] ^ _keystream[i]);
            }
        }

        /// <summary>T = E(J0) xor GHASH(A || pad || C || pad || len(A) || len(C)).</summary>
        private void ComputeTag(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> ciphertext, Span<byte> tag)
        {
            ulong yHigh = 0, yLow = 0;
            Absorb(aad, ref yHigh, ref yLow);
            Absorb(ciphertext, ref yHigh, ref yLow);
            yHigh ^= (ulong)aad.Length * 8;
            yLow ^= (ulong)ciphertext.Length * 8;
            Multiply(ref yHigh, ref yLow);

            Span<byte> j0 = stackalloc byte[16];
            nonce.CopyTo(j0);
            BinaryPrimitives.WriteUInt32BigEndian(j0[12..], 1);
            Span<byte> encrypted = stackalloc byte[16];
            _aes!.EncryptEcb(j0, encrypted, PaddingMode.None);
            BinaryPrimitives.WriteUInt64BigEndian(tag, BinaryPrimitives.ReadUInt64BigEndian(encrypted) ^ yHigh);
            BinaryPrimitives.WriteUInt64BigEndian(tag[8..], BinaryPrimitives.ReadUInt64BigEndian(encrypted[8..]) ^ yLow);
        }

        private void Absorb(ReadOnlySpan<byte> data, ref ulong yHigh, ref ulong yLow)
        {
            while (data.Length >= 16)
            {
                yHigh ^= BinaryPrimitives.ReadUInt64BigEndian(data);
                yLow ^= BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
                Multiply(ref yHigh, ref yLow);
                data = data[16..];
            }

            if (!data.IsEmpty)
            {
                // The final partial block, zero padded.
                Span<byte> last = stackalloc byte[16];
                last.Clear();
                data.CopyTo(last);
                yHigh ^= BinaryPrimitives.ReadUInt64BigEndian(last);
                yLow ^= BinaryPrimitives.ReadUInt64BigEndian(last[8..]);
                Multiply(ref yHigh, ref yLow);
            }
        }

        /// <summary>Y = Y x H in GF(2^128) (SP 800-38D algorithm 1), branch free.</summary>
        private void Multiply(ref ulong xHigh, ref ulong xLow)
        {
            ulong zHigh = 0, zLow = 0;
            ulong vHigh = _hHigh, vLow = _hLow;
            for (var i = 0; i < 128; i++)
            {
                var bit = i < 64 ? (xHigh >> (63 - i)) & 1 : (xLow >> (127 - i)) & 1;
                var mask = 0UL - bit;
                zHigh ^= vHigh & mask;
                zLow ^= vLow & mask;
                var carry = 0UL - (vLow & 1);
                vLow = (vLow >> 1) | (vHigh << 63);
                vHigh = (vHigh >> 1) ^ (0xE100000000000000UL & carry);
            }

            xHigh = zHigh;
            xLow = zLow;
        }
    }
}
