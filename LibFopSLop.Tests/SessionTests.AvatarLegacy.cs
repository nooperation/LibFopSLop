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
                grid.Simulator.Send(
                    MessageId.AvatarPropertiesReply,
                    106,
                    LegacyProfileBody(other, target, "wrong agent", string.Empty, string.Empty, string.Empty, 0, string.Empty),
                    PacketFlags.Reliable);
                grid.Simulator.Send(
                    MessageId.AvatarPropertiesReply,
                    107,
                    LegacyProfileBody(GridFixture.Agent, target, "charter text", string.Empty, string.Empty, string.Empty, 0, "Charter Member"),
                    PacketFlags.Reliable);
                var observed = await ExpectEventAsync<LegacyAvatarProfileEvent>(reader, item => item.Profile.AboutText == "charter text");
                Assert.Equal("Charter Member", observed.Profile.CharterMemberText);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AvatarGroupsReplyIsRequestedThroughTheLegacyProfileAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var target = new Guid("aaaa1111-bbbb-2222-cccc-3333dddd4444");
                var requesting = client.Avatar.GetLegacyGroupsAsync(target, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.AvatarPropertiesRequest, token);
                Assert.Equal(target, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));

                var groupId = new Guid("1234abcd-5678-90ab-cdef-1234567890ab");
                grid.Simulator.Send(MessageId.AvatarGroupsReply, 106, GroupsBody(GridFixture.Agent, target,
                    [(0x1000UL, true, "Member", groupId, "Bad Coders", Guid.Empty)], listInProfile: true), PacketFlags.Reliable);
                var groups = await requesting;
                Assert.Equal(target, groups.AvatarId);
                Assert.True(groups.ListInProfile);
                Assert.Single(groups.Groups);
                Assert.Equal("Bad Coders", groups.Groups[0].GroupName);
                Assert.Equal("Member", groups.Groups[0].GroupTitle);
                Assert.Equal(0x1000UL, groups.Groups[0].GroupPowers);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] GroupsBody(Guid agent, Guid avatar, (ulong Powers, bool AcceptNotices, string Title, Guid GroupId, string GroupName, Guid Insignia)[] rows, bool listInProfile)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(avatar.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                body.AddRange(BitConverter.GetBytes(row.Powers));
                body.Add(row.AcceptNotices ? (byte)1 : (byte)0);
                AddString8(body, row.Title);
                body.AddRange(row.GroupId.ToByteArray(bigEndian: true));
                AddString8(body, row.GroupName);
                body.AddRange(row.Insignia.ToByteArray(bigEndian: true));
            }

            body.Add(listInProfile ? (byte)1 : (byte)0);
            return body.ToArray();
        }


        private static byte[] LegacyProfileBody(Guid agent, Guid avatar, string about, string firstLifeAbout, string bornOn, string profileUrl, byte charterIndex, string charterText)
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
