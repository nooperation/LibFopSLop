using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task FriendshipTerminationIsSentAndIncomingBuddyMessagesArePublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var online = client.Subscribe<FriendOnlineEvent>();
                using var offline = client.Subscribe<FriendOfflineEvent>();
                using var terminated = client.Subscribe<FriendshipTerminatedEvent>();
                using var rights = client.Subscribe<FriendRightsChangedEvent>();
                await using var onlineReader = online.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var offlineReader = offline.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var terminatedReader = terminated.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var rightsReader = rights.ReadAllAsync(token).GetAsyncEnumerator(token);

                var friend = new Guid("aaaa1111-bbbb-2222-cccc-3333dddd4444");

                // OnlineNotification and OfflineNotification share the variable AgentBlock of agent ids.
                grid.Simulator.Send(MessageId.OnlineNotification, 300, PresenceBody(friend), PacketFlags.Reliable);
                var appeared = await ExpectEventAsync<FriendOnlineEvent>(onlineReader, item => item.AgentIds.Contains(friend));
                Assert.Equal(new[] { friend }, appeared.AgentIds);

                grid.Simulator.Send(MessageId.OfflineNotification, 301, PresenceBody(friend), PacketFlags.Reliable);
                var vanished = await ExpectEventAsync<FriendOfflineEvent>(offlineReader, item => item.AgentIds.Contains(friend));
                Assert.Equal(new[] { friend }, vanished.AgentIds);

                // ChangeUserRights: AgentData.AgentID names the related resident, the Rights block holds granted powers.
                grid.Simulator.Send(MessageId.ChangeUserRights, 302, RightsBody(friend, 0x08), PacketFlags.Reliable);
                var changed = await ExpectEventAsync<FriendRightsChangedEvent>(rightsReader, item => item.AgentId == friend);
                var row = Assert.Single(changed.Rights);
                Assert.Equal(GridFixture.Agent, row.RelatedId);
                Assert.Equal(0x08u, row.Rights);

                grid.Simulator.Send(MessageId.TerminateFriendship, 303, ExBody(friend), PacketFlags.Reliable);
                var ended = await ExpectEventAsync<FriendshipTerminatedEvent>(terminatedReader, item => item.OtherId == friend);
                Assert.Equal(friend, ended.OtherId);

                // A null OtherID terminates nothing, and a truncated presence block is ignored.
                grid.Simulator.Send(MessageId.TerminateFriendship, 304, ExBody(Guid.Empty), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.OnlineNotification, 305, new byte[] { 1, 2, 3 }, PacketFlags.Reliable);

                await client.Friends.TerminateAsync(friend, token);
                var sent = await grid.Simulator.ExpectAsync(MessageId.TerminateFriendship, token);
                Assert.Equal(48, sent.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(sent.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(sent.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(friend, new Guid(sent.Body.AsSpan(32, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] PresenceBody(Guid agentId)
        {
            var body = new byte[17];
            body[0] = 1;
            agentId.ToByteArray(bigEndian: true).CopyTo(body, 1);
            return body;
        }

        private static byte[] RightsBody(Guid agentId, uint relatedRights)
        {
            var body = new byte[16 + 1 + 20];
            agentId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            body[16] = 1;
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 17);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(33, 4), relatedRights);
            return body;
        }

        private static byte[] ExBody(Guid otherId)
        {
            var body = new byte[48];
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            GridFixture.Session.ToByteArray(bigEndian: true).CopyTo(body, 16);
            otherId.ToByteArray(bigEndian: true).CopyTo(body, 32);
            return body;
        }
    }
}