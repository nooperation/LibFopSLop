using LibFopSLop.Client.Voice;
using LibFopSLop.WebRtc;

namespace LibFopSLop.Tests
{
    public sealed class VoicePlaybackTests
    {
        private const int Period = 480 * 2; // one 10 ms device period of stereo floats

        // CELT-only fullband 20 ms stereo (TOC 0xFC) with pseudo-random range-coded bytes: always a valid, loud frame.
        private static RtpAudioPacket Frame(int sequence, uint ssrc = 1234)
        {
            var payload = new byte[120];
            new Random(sequence).NextBytes(payload);
            payload[0] = 0xFC;
            return new RtpAudioPacket(ssrc, (ushort)sequence, (uint)(sequence * 960), false, 111, payload);
        }

        private sealed class FakeClock
        {
            public double Now;
        }

        private static (VoicePlayback Playback, FakeClock Clock) Create()
        {
            var clock = new FakeClock();
            return (new VoicePlayback(() => clock.Now), clock);
        }

        private static float ReadPeriods(VoicePlayback playback, int periods)
        {
            var buffer = new float[Period];
            var peak = 0f;
            for (var i = 0; i < periods; i++)
            {
                playback.Read(buffer);
                foreach (var sample in buffer)
                {
                    peak = Math.Max(peak, Math.Abs(sample));
                }
            }

            return peak;
        }

        [Fact]
        public void BuffersToTargetThenPlaysInOrderWithoutConcealment()
        {
            var (playback, clock) = Create();
            playback.Push(Frame(0));
            Assert.Equal(0f, ReadPeriods(playback, 1));
            Assert.False(playback.Stats.Playing);

            var peak = 0f;
            for (var seq = 1; seq < 10; seq++)
            {
                clock.Now += 20;
                playback.Push(Frame(seq));
                peak = Math.Max(peak, ReadPeriods(playback, 2));
            }

            peak = Math.Max(peak, ReadPeriods(playback, playback.Stats.BufferedMs / 10));
            Assert.True(peak > 0.01f);
            var stats = playback.Stats;
            Assert.Equal(10, stats.PacketsReceived);
            Assert.Equal(0, stats.Lost);
            Assert.Equal(0, stats.Concealed);
            Assert.Equal(0, stats.BufferedMs);
        }

        [Fact]
        public void ReorderedPacketsAreNotLost()
        {
            var (playback, _) = Create();
            foreach (var seq in new[] { 0, 2, 1, 4, 3, 5 })
            {
                playback.Push(Frame(seq));
            }

            ReadPeriods(playback, 12);
            Assert.Equal(0, playback.Stats.Lost);
            Assert.Equal(0, playback.Stats.Concealed);
        }

        [Fact]
        public void BufferedFramesCountsOnlyInOrderAudioWhilePlaying()
        {
            // V14: the device pulls no more than this while it holds enough queued audio, so a missing packet keeps its
            // reordering slack instead of being concealed as soon as a later one is here.
            var (playback, _) = Create();
            Assert.Equal(int.MaxValue, playback.BufferedFrames); // idle: silence never runs short
            foreach (var seq in new[] { 0, 1, 2, 3 })
            {
                playback.Push(Frame(seq));
            }

            ReadPeriods(playback, 1); // reaches the 40 ms target and starts playing; 10 ms of frame 0 consumed
            Assert.True(playback.Stats.Playing);
            Assert.Equal(480 + (3 * 960), playback.BufferedFrames);

            playback.Push(Frame(5)); // 4 is missing: frame 5 is not playable yet
            Assert.Equal(480 + (3 * 960), playback.BufferedFrames);
            playback.Push(Frame(4)); // the reordered packet arrives in time
            Assert.Equal(480 + (5 * 960), playback.BufferedFrames);
            ReadPeriods(playback, 11);
            Assert.Equal(0, playback.Stats.Concealed);
            Assert.Equal(0, playback.Stats.Lost);
        }

        [Fact]
        public void MixReportsTheLeastBufferedStream()
        {
            var (first, _) = Create();
            var (second, _) = Create();
            var mix = new VoiceMix();
            Assert.Equal(int.MaxValue, mix.BufferedFrames);
            mix.Add(first);
            mix.Add(second);
            foreach (var seq in new[] { 0, 1, 2 })
            {
                first.Push(Frame(seq));
            }

            first.Read(new float[Period]);
            Assert.Equal(480 + (2 * 960), mix.BufferedFrames); // the idle second stream plays silence
        }

        [Fact]
        public void MissingPacketIsConcealedOnce()
        {
            var (playback, _) = Create();
            foreach (var seq in new[] { 0, 1, 3, 4, 5 })
            {
                playback.Push(Frame(seq));
            }

            ReadPeriods(playback, 12);
            var stats = playback.Stats;
            Assert.Equal(1, stats.Lost);
            Assert.Equal(1, stats.Concealed);
            Assert.Equal(0, stats.FecRecovered); // CELT frames carry no LBRR
        }

        [Fact]
        public void UnderrunConcealsBrieflyThenRebuffersOnNextTalkSpurt()
        {
            var (playback, _) = Create();
            for (var seq = 0; seq < 3; seq++)
            {
                playback.Push(Frame(seq));
            }

            ReadPeriods(playback, 6); // plays the three frames
            ReadPeriods(playback, 30); // 300 ms of nothing
            var stats = playback.Stats;
            Assert.Equal(1, stats.Underruns);
            Assert.Equal(5, stats.Concealed);
            Assert.False(stats.Playing);
            Assert.Equal(0f, ReadPeriods(playback, 2));

            for (var seq = 3; seq < 8; seq++)
            {
                playback.Push(Frame(seq));
            }

            Assert.True(ReadPeriods(playback, 10) > 0.01f);
            Assert.Equal(0, playback.Stats.Lost);
        }

        [Fact]
        public void PacketBehindThePlayoutPointIsLate()
        {
            var (playback, _) = Create();
            foreach (var seq in new[] { 0, 2, 3, 4 })
            {
                playback.Push(Frame(seq));
            }

            ReadPeriods(playback, 6); // seq 0 played, seq 1 concealed, seq 2 played
            playback.Push(Frame(1));
            Assert.Equal(1, playback.Stats.Late);
            Assert.Equal(1, playback.Stats.Lost);
        }

        [Fact]
        public void SequenceWrapIsContinuous()
        {
            var (playback, _) = Create();
            for (var seq = 65533; seq < 65533 + 8; seq++)
            {
                playback.Push(Frame(seq & 0xFFFF));
            }

            ReadPeriods(playback, 16);
            Assert.Equal(0, playback.Stats.Lost);
            Assert.Equal(0, playback.Stats.Late);
        }

        [Fact]
        public void BurstIsTrimmedToTargetLatency()
        {
            var (playback, _) = Create();
            for (var seq = 0; seq < 40; seq++)
            {
                playback.Push(Frame(seq));
            }

            var stats = playback.Stats;
            Assert.True(stats.Trimmed > 0);
            Assert.True(stats.BufferedMs <= stats.TargetDelayMs + 40, $"buffered {stats.BufferedMs} target {stats.TargetDelayMs}");
        }

        [Fact]
        public void NewSsrcResetsTheStream()
        {
            var (playback, _) = Create();
            for (var seq = 0; seq < 4; seq++)
            {
                playback.Push(Frame(seq));
            }

            ReadPeriods(playback, 4);
            for (var seq = 900; seq < 904; seq++)
            {
                playback.Push(Frame(seq, ssrc: 99));
            }

            ReadPeriods(playback, 8);
            Assert.Equal(0, playback.Stats.Lost);
        }

        [Fact]
        public void JitterRaisesTheTargetDelay()
        {
            var (playback, clock) = Create();
            for (var seq = 0; seq < 50; seq++)
            {
                clock.Now += seq % 2 == 0 ? 0 : 60; // pairs arriving 60 ms apart
                playback.Push(Frame(seq));
                ReadPeriods(playback, seq % 2 == 0 ? 0 : 6);
            }

            Assert.True(playback.Stats.TargetDelayMs > 40, $"target {playback.Stats.TargetDelayMs}");
        }

        [Fact]
        public void VolumeAndMuteScaleOutputButNotLevel()
        {
            var (playback, _) = Create();
            for (var seq = 0; seq < 6; seq++)
            {
                playback.Push(Frame(seq));
            }

            playback.Muted = true;
            Assert.Equal(0f, ReadPeriods(playback, 6));
            Assert.True(playback.Stats.Level > 0.001f);
        }
    }
}
