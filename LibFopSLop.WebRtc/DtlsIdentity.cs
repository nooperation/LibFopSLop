using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LibFopSLop.WebRtc
{
    /// <summary>
    /// The local DTLS identity: an ECDSA P-256 key and a short-lived self-signed certificate. WebRTC peers do not
    /// validate a chain; each side checks the other's certificate against the SHA-256 fingerprint carried in the SDP
    /// (RFC 8122, RFC 8827). libwebrtc generates the same kind of identity per peer connection.
    /// </summary>
    public sealed class DtlsIdentity : IDisposable
    {
        private DtlsIdentity(ECDsa key, byte[] certificate)
        {
            Key = key;
            Certificate = certificate;
            Fingerprint = FormatFingerprint(SHA256.HashData(certificate));
        }

        /// <summary>The signing key for the DTLS CertificateVerify / ServerKeyExchange signatures.</summary>
        public ECDsa Key { get; }

        /// <summary>The DER-encoded X.509 certificate sent in the DTLS Certificate message.</summary>
        public byte[] Certificate { get; }

        /// <summary>The SDP <c>a=fingerprint:sha-256</c> value: upper-case hex pairs separated by colons.</summary>
        public string Fingerprint { get; }

        public static DtlsIdentity Create()
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=WebRTC", key, HashAlgorithmName.SHA256);
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
            return new DtlsIdentity(key, certificate.RawData);
        }

        /// <summary>Formats a digest as an SDP fingerprint ("AB:CD:...").</summary>
        public static string FormatFingerprint(ReadOnlySpan<byte> digest)
        {
            return Convert.ToHexString(digest).Chunk(2).Select(pair => new string(pair)).Aggregate((left, right) => left + ":" + right);
        }

        /// <summary>True when <paramref name="certificate"/>'s SHA-256 digest matches an SDP fingerprint value.</summary>
        public static bool MatchesFingerprint(ReadOnlySpan<byte> certificate, string fingerprint)
        {
            return string.Equals(FormatFingerprint(SHA256.HashData(certificate)), fingerprint.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            Key.Dispose();
        }
    }
}
