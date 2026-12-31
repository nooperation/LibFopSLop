using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Tests
{
    public sealed class VoiceSessionTests
    {
        private static readonly Guid Alice = Guid.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly Guid Bob = Guid.Parse("66666666-7777-8888-9999-000000000000");

        [Theory]
        [InlineData(true, 30000, null)]
        [InlineData(true, 46000, "NoAnswer")]
        [InlineData(false, 5000, null)]
        [InlineData(false, 9000, "PeerLeft")]
        public void ACallNobodyComesToEnds(bool isOwnCall, long aloneMs, string? reason) =>
            Assert.Equal(reason, VoiceSession.EndOfLonelyCall(isOwnCall, aloneMs));

        [Fact]
        public async Task PrimaryJoinAddsParticipantAndUpdatesApply()
        {
            await using var client = new SecondLifeClient();
            var session = new VoiceSession(client);
            var before = session.Version;
            Assert.Null(session.ApplyData($"{{\"{Alice}\":{{\"j\":{{\"p\":true}}}}}}"));
            session.ApplyData($"{{\"{Alice}\":{{\"p\":64,\"v\":true}}}}");
            var alice = Assert.Single(session.Participants);
            Assert.Equal(Alice, alice.AgentId);
            Assert.True(alice.IsSpeaking);
            Assert.Equal(0.5f, alice.Level);
            Assert.False(alice.IsModeratorMuted);
            Assert.True(session.Version > before);

            session.ApplyData($"{{\"{Alice}\":{{\"v\":false,\"m\":true}}}}");
            alice = Assert.Single(session.Participants);
            Assert.False(alice.IsSpeaking);
            Assert.True(alice.IsModeratorMuted);

            session.ApplyData($"{{\"{Alice}\":{{\"l\":true}}}}");
            Assert.Empty(session.Participants);
        }

        [Fact]
        public async Task OnlyTheServerSomeoneBelongsToCanTurnTheirVoiceOff()
        {
            await using var client = new SecondLifeClient();
            var session = new VoiceSession(client);
            session.ApplyData($"{{\"{Alice}\":{{\"j\":{{\"p\":true}}}}}}", region: 1);
            session.ApplyData($"{{\"{Alice}\":{{\"m\":true}}}}", region: 2);
            Assert.False(Assert.Single(session.Participants).IsModeratorMuted);
            session.ApplyData($"{{\"{Alice}\":{{\"m\":true}}}}", region: 1);
            Assert.True(Assert.Single(session.Participants).IsModeratorMuted);
        }

        [Fact]
        public async Task NonPrimaryJoinAndUnknownUpdatesAreIgnored()
        {
            await using var client = new SecondLifeClient();
            var session = new VoiceSession(client);
            session.ApplyData($"{{\"{Alice}\":{{\"j\":{{}}}}}}");
            session.ApplyData($"{{\"{Bob}\":{{\"p\":100,\"v\":true}}}}");
            session.ApplyData($"{{\"00000000-0000-0000-0000-000000000000\":{{\"j\":{{\"p\":true}}}},\"not-a-uuid\":{{\"j\":{{\"p\":true}}}}}}");
            session.ApplyData("[1,2]");
            session.ApplyData("{broken");
            Assert.Empty(session.Participants);
        }

        [Fact]
        public async Task LeaveFromANeighbourServerKeepsTheParticipant()
        {
            // Alice is primary on region A; region B's server also reports her (cross-region voice) and then her leave.
            const ulong RegionA = (256000UL << 32) | 256000UL;
            const ulong RegionB = (256256UL << 32) | 256000UL;
            await using var client = new SecondLifeClient();
            var session = new VoiceSession(client);
            session.ApplyData($"{{\"{Alice}\":{{\"j\":{{\"p\":true}}}}}}", RegionA);
            session.ApplyData($"{{\"{Alice}\":{{\"j\":{{}}}}}}", RegionB);
            session.ApplyData($"{{\"{Alice}\":{{\"l\":true}}}}", RegionB);
            Assert.Single(session.Participants);

            // She crosses into B: B's primary join moves her, and then A's leave no longer removes her.
            session.ApplyData($"{{\"{Alice}\":{{\"j\":{{\"p\":true}}}}}}", RegionB);
            session.ApplyData($"{{\"{Alice}\":{{\"l\":true}}}}", RegionA);
            Assert.Single(session.Participants);
            session.ApplyData($"{{\"{Alice}\":{{\"l\":true}}}}", RegionB);
            Assert.Empty(session.Participants);
        }

        [Fact]
        public void MixSumsStreamsAndAppliesGainOnce()
        {
            var mix = new VoiceMix();
            var buffer = new float[64];
            mix.Read(buffer);
            Assert.All(buffer, sample => Assert.Equal(0f, sample));

            mix.Add(new ConstantStream(0.25f));
            mix.Add(new ConstantStream(0.5f));
            mix.Volume = 0.5f;
            Assert.Equal(2, mix.Streams.Count);
            mix.Read(buffer);
            Assert.All(buffer, sample => Assert.Equal(0.375f, sample, 5));
            mix.Muted = true;
            mix.Read(buffer);
            Assert.All(buffer, sample => Assert.Equal(0f, sample));
            Assert.Equal(0.75f, mix.Stats.Level, 3);
        }

        private sealed class ConstantStream(float value) : IVoiceAudioSource
        {
            public void Read(Span<float> stereo) => stereo.Fill(value);
        }

        [Fact]
        public async Task JoinOfMutedOrRegainedSpeakerRepliesWithMaps()
        {
            await using var client = new SecondLifeClient();
            var session = new VoiceSession(client);
            session.SetUserMute(Alice, true);
            session.SetUserVolume(Bob, 0.5f);
            var reply = session.ApplyData($"{{\"{Alice}\":{{\"j\":{{\"p\":true}}}},\"{Bob}\":{{\"j\":{{\"p\":true}}}}}}");
            Assert.Equal($"{{\"m\":{{\"{Alice}\":true}},\"ug\":{{\"{Bob}\":100}}}}", reply);
            Assert.Equal(2, session.Participants.Count);
        }

        [Fact]
        public void PositionJsonUsesCentimetresAndTruncatedQuaternion()
        {
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            var avatar = new VoicePose(256128.257, 256064.5, 31.009, rotation);
            var listener = new VoicePose(256130, 256064, 33, Quaternion.Identity);
            Assert.Equal(
                "{\"sp\":{\"x\":25612825,\"y\":25606450,\"z\":3100},\"sh\":{\"x\":0,\"y\":0,\"z\":70,\"w\":70},"
                + "\"lp\":{\"x\":25613000,\"y\":25606400,\"z\":3300},\"lh\":{\"x\":0,\"y\":0,\"z\":0,\"w\":100}}",
                VoiceSession.PositionJson(avatar, listener));
        }
    }
}
