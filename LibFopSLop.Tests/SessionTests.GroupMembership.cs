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

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Groups.SetContributionAsync(groupId, -1, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}