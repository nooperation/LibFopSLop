using System.Buffers.Binary;
using System.Security.Cryptography;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Tests
{
    public sealed class SrtpDtlsTests
    {
        [Fact]
        public void TlsPrfSha256MatchesKnownVector()
        {
            var output = TlsPrf.Compute(Convert.FromHexString("9bbe436ba940f017b17652849a71db35"), "test label",
                Convert.FromHexString("a0ba9f936cda311827a6f796ffd5198c"), 100);
            Assert.Equal(
                "E3F229BA727BE17B8D122620557CD453C2AAB21D07C3D495329B52D4E61EDB5A6B301791E90D35C9C9A46B4E14BAF9AF0FA022F7077DEF17ABFD3797C0564BAB4FBC91666E9DEF9B97FCE34F796789BAA48082D122EE42C5A72E5A5110FFF70187347B66",
                Convert.ToHexString(output));
        }

        [Fact]
        public void SrtpKeyDerivationMatchesRfc3711AppendixB3()
        {
            using var master = Aes.Create();
            master.Key = Convert.FromHexString("E1F97A0D3E018BE0D64FA32C06DE4139");
            var salt = Convert.FromHexString("0EC675AD498AFEEBB6960B3AABE6");
            Assert.Equal("C61E7A93744F39EE10734AFE3FF7A087", Convert.ToHexString(SrtpContext.Derive(master, salt, 0, 16)));
            Assert.Equal("30CBBC08863D8C85D49DB34A9AE1", Convert.ToHexString(SrtpContext.Derive(master, salt, 2, 14)));
            Assert.Equal("CEBE321F6FF7716B6FD4AB49AF256A156D38BAA4", Convert.ToHexString(SrtpContext.Derive(master, salt, 1, 20)));
        }

        private static byte[] Rtp(ushort seq, uint ssrc, byte[] payload)
        {
            var packet = new byte[12 + payload.Length];
            packet[0] = 0x80;
            packet[1] = 111;
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), seq);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), seq * 960u);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), ssrc);
            payload.CopyTo(packet, 12);
            return packet;
        }

        [Fact]
        public void SrtpRoundTripsAcrossSequenceWrapAndRejectsReplayAndTamper()
        {
            var key = RandomNumberGenerator.GetBytes(16);
            var salt = RandomNumberGenerator.GetBytes(14);
            using var sender = new SrtpContext(key, salt);
            using var receiver = new SrtpContext(key, salt);
            byte[]? last = null;
            for (var step = 0; step < 6; step++)
            {
                var seq = (ushort)(65533 + step);
                var payload = RandomNumberGenerator.GetBytes(37 + step);
                var plain = Rtp(seq, 0xCAFEBABE, payload);
                var protectedPacket = sender.ProtectRtp(plain);
                Assert.Equal(plain.Length + 10, protectedPacket.Length);
                Assert.NotEqual(payload, protectedPacket.AsSpan(12, payload.Length).ToArray());
                Assert.Equal(plain, receiver.UnprotectRtp(protectedPacket));
                last = protectedPacket;
            }

            Assert.Null(receiver.UnprotectRtp(last!));
            var tampered = sender.ProtectRtp(Rtp(3, 0xCAFEBABE, [1, 2, 3]));
            tampered[13] ^= 1;
            Assert.Null(receiver.UnprotectRtp(tampered));
        }

        [Fact]
        public void SrtcpRoundTrips()
        {
            var key = RandomNumberGenerator.GetBytes(16);
            var salt = RandomNumberGenerator.GetBytes(14);
            using var sender = new SrtpContext(key, salt);
            using var receiver = new SrtpContext(key, salt);
            var report = new byte[] { 0x80, 201, 0, 1, 0x12, 0x34, 0x56, 0x78, 9, 9, 9, 9 };
            Assert.True(SrtpContext.IsRtcp(report));
            var protectedPacket = sender.ProtectRtcp(report);
            Assert.Equal(report, receiver.UnprotectRtcp(protectedPacket));
            Assert.Null(receiver.UnprotectRtcp(protectedPacket));
        }
    }
}
