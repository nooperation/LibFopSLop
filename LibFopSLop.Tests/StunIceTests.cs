using System.Net;
using System.Text;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Tests
{
    public sealed class StunIceTests
    {
        // RFC 5769 2.1 sample request (short-term credential "VOkJxbRl1RmTxUk/WvJxBt").
        private static readonly byte[] SampleRequest = Convert.FromHexString(
            "000100582112a442b7e7a701bc34d686fa87dfae" +
            "802200105354554e20746573742063" + "6c69656e74" +
            "002400046e0001ff" +
            "80290008932ff9b151263b36" +
            "000600096576746a3a68367659202020" +
            "000800149aeaa70cbfd8cb56781ef2b5b2d3f249c1b571a2" +
            "80280004e57a3bcf");

        // RFC 5769 2.2 sample IPv4 response: mapped address 192.0.2.1:32853.
        private static readonly byte[] SampleResponse = Convert.FromHexString(
            "0101003c2112a442b7e7a701bc34d686fa87dfae" +
            "8022000b7465737420766563746f7220" +
            "002000080001a147e112a643" +
            "000800142b91f599fd9e90c38c7489f92af9ba53f06be7d7" +
            "80280004c07d4c96");

        private static readonly byte[] SamplePassword = Encoding.UTF8.GetBytes("VOkJxbRl1RmTxUk/WvJxBt");

        [Fact]
        public void Rfc5769RequestVerifies()
        {
            var message = StunMessage.Parse(SampleRequest);
            Assert.NotNull(message);
            Assert.Equal(StunMessage.BindingRequest, message.Type);
            Assert.Equal("evtj:h6vY", message.Username);
            Assert.True(message.VerifyFingerprint());
            Assert.True(message.VerifyIntegrity(SamplePassword));
            Assert.False(message.VerifyIntegrity(Encoding.UTF8.GetBytes("wrong")));
        }

        [Fact]
        public void Rfc5769ResponseDecodesXorMappedAddress()
        {
            var message = StunMessage.Parse(SampleResponse);
            Assert.NotNull(message);
            Assert.True(message.VerifyFingerprint());
            Assert.True(message.VerifyIntegrity(SamplePassword));
            Assert.Equal(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 32853), message.MappedAddress);
        }

        [Fact]
        public void EncodedMessageVerifiesAndRoundTripsAddress()
        {
            var endpoint = new IPEndPoint(IPAddress.Parse("10.1.2.3"), 60001);
            var message = new StunMessage { Type = StunMessage.BindingSuccess }.AddXorMappedAddress(endpoint).AddString(StunMessage.AttrUsername, "abc");
            var parsed = StunMessage.Parse(message.Encode(SamplePassword));
            Assert.NotNull(parsed);
            Assert.True(parsed.VerifyIntegrity(SamplePassword));
            Assert.True(parsed.VerifyFingerprint());
            Assert.Equal(endpoint, parsed.MappedAddress);
            Assert.Equal("abc", parsed.Username);
        }

        [Fact]
        public async Task LoopbackChecksSelectThePeer()
        {
            var token = TestContext.Current.CancellationToken;
            using var controlling = new IceTransport("ctrl", "controlling-password-123");
            using var peer = new IceTransport("peer", "peer-password-1234567890");
            var dtls = new TaskCompletionSource<byte[]>();
            controlling.DtlsReceived = packet => dtls.TrySetResult(packet.ToArray());
            // The peer answers checks but has no candidates of its own: start it with a dummy target so it receives.
            _ = peer.ConnectAsync("ctrl", "controlling-password-123",
                [new IceCandidate("1", 1, "udp", 1, "127.0.0.1", 9, "host")], token);
            var selected = await controlling.ConnectAsync("peer", "peer-password-1234567890",
                [new IceCandidate("1", 1, "udp", 100, "127.0.0.1", peer.LocalPort, "host")], token).WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(peer.LocalPort, selected.Port);
            Assert.Equal(controlling.LocalPort, controlling.MappedAddress!.Port);
            Assert.InRange(controlling.LocalPort, 1, 65535);
        }
    }
}
