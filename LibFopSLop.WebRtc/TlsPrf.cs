using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>The TLS 1.2 PRF with P_SHA256 (RFC 5246 5), used for DTLS 1.2 keys, Finished and the RFC 5705 exporter.</summary>
    internal static class TlsPrf
    {
        public static byte[] Compute(ReadOnlySpan<byte> secret, string label, ReadOnlySpan<byte> seed, int length)
        {
            var labelSeed = new byte[label.Length + seed.Length];
            Encoding.ASCII.GetBytes(label, labelSeed);
            seed.CopyTo(labelSeed.AsSpan(label.Length));
            var output = new byte[length];
            Span<byte> a = stackalloc byte[32];
            HMACSHA256.HashData(secret, labelSeed, a);
            var input = new byte[32 + labelSeed.Length];
            labelSeed.CopyTo(input, 32);
            Span<byte> block = stackalloc byte[32];
            for (var offset = 0; offset < length; offset += 32)
            {
                a.CopyTo(input);
                HMACSHA256.HashData(secret, input, block);
                block[..Math.Min(32, length - offset)].CopyTo(output.AsSpan(offset));
                HMACSHA256.HashData(secret, a, block);
                block.CopyTo(a);
            }

            return output;
        }
    }
}
