using System.Security.Cryptography;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Tests
{
    public sealed class VoiceSignalingTests
    {
        // Shape of the Dore answer recorded 2026-12-20 (Janus gateway, ice-lite, setup:active); password replaced.
        private const string JanusAnswer =
            "v=0\r\no=- 1797823318716441 1 IN IP4 34.217.19.206\r\ns=Secondlife 285b11a3-2cb8-12cb-3669-fccdffb06651\r\nt=0 0\r\n" +
            "a=group:BUNDLE 0 1\r\na=ice-options:trickle\r\n" +
            "a=fingerprint:sha-256 C7:2C:48:6D:35:E0:11:B4:FA:D1:5B:05:55:8A:44:4F:62:15:3E:D1:DB:CC:E8:CA:AE:8C:BD:B3:18:B8:E1:36\r\n" +
            "a=extmap-allow-mixed\r\na=msid-semantic: WMS *\r\na=ice-lite\r\n" +
            "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\nc=IN IP4 34.217.19.206\r\na=sendrecv\r\na=mid:0\r\na=rtcp-mux\r\n" +
            "a=ice-ufrag:rxdN\r\na=ice-pwd:0123456789abcdefghijkl\r\na=ice-options:trickle\r\na=setup:active\r\n" +
            "a=rtpmap:111 opus/48000/2\r\na=fmtp:111 maxplaybackrate=48000; stereo=1; sprop-stereo=1; useinbandfec=1\r\n" +
            "a=msid:janus janus0\r\na=ssrc:2287463872 cname:janus\r\n" +
            "a=candidate:1 1 udp 2015363327 34.217.19.206 10710 typ host\r\n" +
            "a=candidate:2 1 tcp 1015021823 34.217.19.206 0 typ host tcptype active\r\n" +
            "a=candidate:3 1 tcp 1010827519 34.217.19.206 12834 typ host tcptype passive\r\na=end-of-candidates\r\n" +
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\nc=IN IP4 34.217.19.206\r\na=sendrecv\r\na=mid:1\r\na=sctp-port:5000\r\n" +
            "a=ice-ufrag:rxdN\r\na=ice-pwd:0123456789abcdefghijkl\r\na=ice-options:trickle\r\na=setup:active\r\n" +
            "a=candidate:1 1 udp 2015363327 34.217.19.206 10710 typ host\r\na=end-of-candidates\r\n";

        [Fact]
        public void JanusAnswerParsesTransportAndCandidates()
        {
            var answer = SessionDescription.Parse(JanusAnswer);
            Assert.Equal("rxdN", answer.IceUfrag);
            Assert.Equal("0123456789abcdefghijkl", answer.IcePassword);
            Assert.Equal("active", answer.Setup);
            Assert.True(answer.IceLite);
            Assert.Equal("sha-256", answer.FingerprintAlgorithm);
            Assert.StartsWith("C7:2C:48", answer.Fingerprint);
            Assert.Equal(111, answer.OpusPayload);
            Assert.Equal(5000, answer.SctpPort);
            Assert.Equal(65536, answer.MaxMessageSize);
            Assert.Equal(["0", "1"], answer.Mids);
            Assert.Equal(2287463872u, answer.RemoteAudioSsrc);
            Assert.Equal(4, answer.Candidates.Count);
            var udp = answer.Candidates[0];
            Assert.Equal("udp", udp.Protocol);
            Assert.Equal(10710, udp.Port);
            Assert.Equal("34.217.19.206", udp.Address);
            Assert.Equal("host", udp.Type);
            Assert.Equal(2015363327u, udp.Priority);
        }

        [Fact]
        public void OfferCarriesBundleOpusDataChannelAndFingerprint()
        {
            using var identity = DtlsIdentity.Create();
            var offer = SessionDescription.WriteOffer("abcd", "0123456789abcdefghijklmn", identity.Fingerprint, 1234);
            Assert.All(offer.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), line => Assert.DoesNotContain('\n', line));
            Assert.Contains("a=group:BUNDLE 0 1\r\n", offer);
            Assert.Contains("m=audio 9 UDP/TLS/RTP/SAVPF 111\r\n", offer);
            Assert.Contains("a=rtpmap:111 opus/48000/2\r\n", offer);
            Assert.Contains("stereo=1;sprop-stereo=1;maxplaybackrate=48000", offer);
            Assert.Contains("m=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n", offer);
            Assert.Contains("a=fingerprint:sha-256 " + identity.Fingerprint + "\r\n", offer);
            var parsed = SessionDescription.Parse(offer);
            Assert.Equal("abcd", parsed.IceUfrag);
            Assert.Equal("actpass", parsed.Setup);
            Assert.Equal(1234u, parsed.RemoteAudioSsrc);
            Assert.True(DtlsIdentity.MatchesFingerprint(identity.Certificate, parsed.Fingerprint));
        }

        [Fact]
        public void FingerprintMatchesTheCertificateDigest()
        {
            using var identity = DtlsIdentity.Create();
            Assert.Equal(95, identity.Fingerprint.Length);
            Assert.Equal(DtlsIdentity.FormatFingerprint(SHA256.HashData(identity.Certificate)), identity.Fingerprint);
            Assert.False(DtlsIdentity.MatchesFingerprint(new byte[] { 1, 2, 3 }, identity.Fingerprint));
        }

        [Fact]
        public void CandidateRoundTripsAndComputesHostPriority()
        {
            var candidate = IceCandidate.Parse("a=candidate:1 1 udp 2015363327 34.217.19.206 10710 typ host generation 0");
            Assert.NotNull(candidate);
            Assert.Equal("candidate:1 1 udp 2015363327 34.217.19.206 10710 typ host", candidate.ToString());
            Assert.Equal(2130706431u, IceCandidate.ComputePriority(126, 65535, 1));
            Assert.Null(IceCandidate.Parse("candidate:bad"));
        }
    }
}
