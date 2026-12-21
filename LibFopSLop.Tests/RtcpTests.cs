using LibFopSLop.Client.Voice;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Tests
{
    public sealed class RtcpTests
    {
        [Fact]
        public void SenderReportWithBlockAndCnameRoundTrips()
        {
            var buffer = new byte[256];
            var info = new RtcpSenderInfo(0x0123456789ABCDEFUL, 960_000, 500, 40_000);
            var block = new RtcpReportBlock(0xCAFEBABE, 25, -3, 0x0001_0010, 144, 0x89AB_CDEF, 65536 / 2);
            var length = Rtcp.WriteCompound(buffer, 0x11223344, info, [block], "abcdefghijklmnop");
            Assert.Equal(0, length % 4);
            // SR header (8) + sender info (20) + block (24), then SDES: 4 header + 4 SSRC + 2 + 16 + END, padded to 28.
            Assert.Equal(52 + 4 + 24, length);
            Assert.Equal(0x81, buffer[0]);
            Assert.Equal(Rtcp.SenderReport, buffer[1]);
            Assert.Equal(Rtcp.SourceDescription, buffer[53]);

            RtcpSenderInfo? parsedInfo = null;
            var blocks = new List<(uint Reporter, RtcpReportBlock Block)>();
            Rtcp.Parse(buffer.AsSpan(0, length), (ssrc, sender) =>
            {
                Assert.Equal(0x11223344u, ssrc);
                parsedInfo = sender;
            }, (reporter, parsed) => blocks.Add((reporter, parsed)));
            Assert.Equal(info, parsedInfo);
            Assert.Single(blocks);
            Assert.Equal(0x11223344u, blocks[0].Reporter);
            Assert.Equal(block, blocks[0].Block);
        }

        [Fact]
        public void ReceiverReportWithoutBlocksIsMinimal()
        {
            var buffer = new byte[64];
            var length = Rtcp.WriteCompound(buffer, 7, null, [], "c");
            // RR 8 + SDES (4 + 4 + 2 + 1 + END = 12, padded 12).
            Assert.Equal(8 + 12, length);
            Assert.Equal(0x80, buffer[0]);
            Assert.Equal(Rtcp.ReceiverReport, buffer[1]);
            var called = false;
            Rtcp.Parse(buffer.AsSpan(0, length), (_, _) => called = true, (_, _) => called = true);
            Assert.False(called);
        }

        [Fact]
        public void StatisticsCountLossAcrossTheSequenceWrap()
        {
            var stats = new RtpReceiveStatistics(42);
            ushort sequence = 65530;
            uint timestamp = 1000;
            var time = 0.0;
            for (var i = 0; i < 20; i++)
            {
                if (i != 3 && i != 9)
                {
                    stats.Update(sequence, timestamp, time);
                }

                sequence++;
                timestamp += 960;
                time += 0.02;
            }

            var block = stats.CreateReportBlock(0, 0);
            Assert.Equal(65536u + 13, block.HighestSequence); // 65530 + 19 wrapped once
            Assert.Equal(2, block.CumulativeLost);
            Assert.Equal((byte)(2 * 256 / 20), block.FractionLost);
            Assert.True(block.Jitter < 2, $"jitter {block.Jitter} for perfectly paced packets");

            // The next interval with no loss reports fraction 0 while the cumulative count stays.
            for (var i = 0; i < 10; i++)
            {
                stats.Update(sequence++, timestamp += 960, time += 0.02);
            }

            var next = stats.CreateReportBlock(0, 0);
            Assert.Equal(0, next.FractionLost);
            Assert.Equal(2, next.CumulativeLost);
        }

        [Fact]
        public void JitterGrowsWithArrivalVariation()
        {
            var stats = new RtpReceiveStatistics(1);
            for (var i = 0; i < 200; i++)
            {
                // ±5 ms alternating arrival error.
                stats.Update((ushort)i, (uint)(i * 960), (i * 0.02) + ((i % 2) * 0.005));
            }

            Assert.InRange(stats.JitterMs, 3, 6);
        }

        [Fact]
        public void ReportSurvivesSrtcpProtection()
        {
            var key = new byte[16];
            var salt = new byte[14];
            new Random(5).NextBytes(key);
            new Random(6).NextBytes(salt);
            using var sender = new SrtpContext(key, salt);
            using var receiver = new SrtpContext(key, salt);
            var buffer = new byte[128];
            var length = Rtcp.WriteCompound(buffer, 99, new RtcpSenderInfo(Rtcp.ToNtp(DateTime.UtcNow), 1, 2, 3), [new RtcpReportBlock(5, 0, 0, 10, 0, 0, 0)], "cname");
            var protectedPacket = sender.ProtectRtcp(buffer.AsSpan(0, length));
            Assert.True(SrtpContext.IsRtcp(protectedPacket));
            var plain = receiver.UnprotectRtcp(protectedPacket);
            Assert.NotNull(plain);
            Assert.Equal(buffer.AsSpan(0, length).ToArray(), plain);
        }

        [Fact]
        public void NtpMiddleWordsGiveTheRoundTrip()
        {
            var sent = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var lsr = Rtcp.Middle(Rtcp.ToNtp(sent));
            var dlsr = (uint)(0.25 * 65536); // the far end held our SR for 250 ms
            var now = Rtcp.Middle(Rtcp.ToNtp(sent.AddMilliseconds(330)));
            Assert.Equal(80, (now - lsr - dlsr) * 1000.0 / 65536, 0);
        }

        [Fact]
        public void UplinkLossBucketsUseHysteresis()
        {
            Assert.Equal(0, VoiceMicrophone.LossBucket(0.005, 0));
            Assert.Equal(0.01, VoiceMicrophone.LossBucket(0.03, 0));
            Assert.Equal(0.01, VoiceMicrophone.LossBucket(0.055, 0.01)); // needs 6 % to step up to 5 %
            Assert.Equal(0.05, VoiceMicrophone.LossBucket(0.061, 0.01));
            Assert.Equal(0.05, VoiceMicrophone.LossBucket(0.045, 0.05)); // and falls back only under 4 %
            Assert.Equal(0.01, VoiceMicrophone.LossBucket(0.035, 0.05));
            Assert.Equal(0.20, VoiceMicrophone.LossBucket(0.5, 0));
        }
    }
}
