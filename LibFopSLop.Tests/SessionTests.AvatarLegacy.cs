using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LegacyAvatarProfileRequestsTheAvatarAndMatchesTheReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var target = new Guid("99999999-8888-7777-6666-555555555555");
                var requesting = client.Avatar.GetLegacyProfileAsync(target, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.AvatarPropertiesRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(target, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.AvatarPropertiesReply, 106,
                    LegacyProfileBody(GridFixture.Agent, target, "hello there", "first life", "1/1/2004", "https://example.invalid", charterIndex: 2, charterText: string.Empty),
                    PacketFlags.Reliable);
                var profile = await requesting;
                Assert.Equal(target, profile.AvatarId);
                Assert.Equal("hello there", profile.AboutText);
                Assert.Equal("first life", profile.FirstLifeAboutText);
                Assert.Equal("1/1/2004", profile.BornOn);
                Assert.Equal("https://example.invalid", profile.ProfileUrl);
                Assert.Equal(2, profile.CharterMemberIndex);
                Assert.Equal(0x40u, profile.Flags);
                Assert.NotEqual(Guid.Empty, profile.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AvatarPropertiesReplyForAnotherAgentIsIgnoredAndUnsolicitedRepliesArePublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<LegacyAvatarProfileEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var target = new Guid("11112222-3333-4444-5555-666677778888");
                var other = new Guid("aaaabbbb-cccc-dddd-eeee-ffff00001111");

                // Replies addressed to another agent must not be accepted.
                grid.Simulator.Send(MessageId.AvatarPropertiesReply, 106,
                    LegacyProfileBody(other, target, "wrong agent", string.Empty, string.Empty, string.Empty, 0, string.Empty), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.AvatarPropertiesReply, 107,
                    LegacyProfileBody(GridFixture.Agent, target, "charter text", string.Empty, string.Empty, string.Empty, 0, "Charter Member"), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<LegacyAvatarProfileEvent>(reader, item => item.Profile.AboutText == "charter text");
                Assert.Equal("Charter Member", observed.Profile.CharterMemberText);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] LegacyProfileBody(Guid agent, Guid avatar, string about, string firstLifeAbout, string bornOn,
            string profileUrl, byte charterIndex, string charterText)
        {
            var aboutBytes = System.Text.Encoding.UTF8.GetBytes(about);
            var firstLifeBytes = System.Text.Encoding.UTF8.GetBytes(firstLifeAbout);
            var bornBytes = System.Text.Encoding.UTF8.GetBytes(bornOn);
            var urlBytes = System.Text.Encoding.UTF8.GetBytes(profileUrl);
            var charterBytes = charterText.Length == 0 ? new[] { charterIndex } : System.Text.Encoding.UTF8.GetBytes(charterText + "\0");
            var body = new byte[16 + 16 + 16 + 16 + 16 + 2 + aboutBytes.Length + 1 + 1 + firstLifeBytes.Length + 1
                + 1 + bornBytes.Length + 1 + 1 + urlBytes.Length + 1 + 1 + charterBytes.Length + 4];
            var offset = 0;
            agent.ToByteArray(bigEndian: true).CopyTo(body, offset);
            offset += 16;
            avatar.ToByteArray(bigEndian: true).CopyTo(body, offset);
            offset += 16;
            new Guid("12121212-3434-5656-7878-909090909090").ToByteArray(bigEndian: true).CopyTo(body, offset);
            offset += 16;
            new Guid("13131313-3535-5757-7979-919191919191").ToByteArray(bigEndian: true).CopyTo(body, offset);
            offset += 16;
            Guid.Empty.ToByteArray(bigEndian: true).CopyTo(body, offset);
            offset += 16;
            BitConverter.TryWriteBytes(body.AsSpan(offset), checked((ushort)(aboutBytes.Length + 1)));
            offset += 2;
            aboutBytes.CopyTo(body, offset);
            offset += aboutBytes.Length;
            body[offset++] = 0;
            WriteString8(body, ref offset, firstLifeBytes);
            WriteString8(body, ref offset, bornBytes);
            WriteString8(body, ref offset, urlBytes);
            body[offset++] = checked((byte)charterBytes.Length);
            charterBytes.CopyTo(body, offset);
            offset += charterBytes.Length;
            BitConverter.TryWriteBytes(body.AsSpan(offset), 0x40u);
            return body;
        }

        private static void WriteString8(byte[] body, ref int offset, byte[] bytes)
        {
            body[offset++] = checked((byte)(bytes.Length + 1));
            bytes.CopyTo(body, offset);
            offset += bytes.Length;
            body[offset++] = 0;
        }
    }
}
