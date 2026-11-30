using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GroupContributionAndNoticesSendTheViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var groupId = new Guid("abcdabcd-1234-5678-9abc-def012345678");
                // The viewer only sends these updates for a group in the agent's mGroups list.
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
                    writer.Write((byte)1);
                    writer.Write(groupId.ToByteArray(bigEndian: true));
                    writer.Write(0UL);
                    writer.Write((byte)1);
                    writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
                    writer.Write(0);
                    var name = System.Text.Encoding.UTF8.GetBytes("Fixture Group");
                    writer.Write((byte)(name.Length + 1));
                    writer.Write(name);
                    writer.Write((byte)0);
                    grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 110, stream.ToArray());
                }

                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == groupId), token);
                await client.Groups.SetContributionAsync(groupId, 250, token);
                var contribution = await grid.Simulator.ExpectAsync(MessageId.SetGroupContribution, token);
                Assert.True((contribution.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(52, contribution.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(contribution.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(contribution.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(groupId, new Guid(contribution.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(250, BitConverter.ToInt32(contribution.Body, 48));

                await client.Groups.SetAcceptNoticesAsync(groupId, acceptNotices: false, listInProfile: false, token);
                var notices = await grid.Simulator.ExpectAsync(MessageId.SetGroupAcceptNotices, token);
                Assert.Equal(50, notices.Body.Length);
                Assert.Equal(groupId, new Guid(notices.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0, notices.Body[48]);
                Assert.Equal(0, notices.Body[49]);
                var membership = Assert.Single(client.Groups.Memberships, item => item.GroupId == groupId);
                Assert.Equal((250, false, false), (membership.Contribution, membership.AcceptNotices, membership.ListInProfile));

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Groups.SetContributionAsync(groupId, -1, token));

                // A group the agent does not belong to is refused before any packet, as LLAgent does.
                var other = Guid.NewGuid();
                Assert.Equal("GroupMembershipRequired",
                    (await Assert.ThrowsAsync<GroupException>(() => client.Groups.SetContributionAsync(other, 5, token))).Code);
                Assert.Equal("GroupMembershipRequired",
                    (await Assert.ThrowsAsync<GroupException>(() => client.Groups.SetAcceptNoticesAsync(other, true, true, token))).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.SetGroupContribution, TimeSpan.FromMilliseconds(50), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}