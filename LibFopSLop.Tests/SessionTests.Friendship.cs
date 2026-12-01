using System.Buffers.Binary;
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

                // A rights row for an untracked resident is published but does not create a buddy (viewer processChange).
                grid.Simulator.Send(MessageId.ChangeUserRights, 297, OwnRightsBody(friend, 0x01), PacketFlags.Reliable);
                var untracked = await ExpectEventAsync<FriendRightsChangedEvent>(rightsReader, item => item.AgentId == GridFixture.Agent);
                Assert.Equal(friend, Assert.Single(untracked.Rights).RelatedId);
                Assert.Empty(client.Friends.Buddies);

                // OnlineNotification and OfflineNotification share the variable AgentBlock of agent ids.
                grid.Simulator.Send(MessageId.OnlineNotification, 300, PresenceBody(friend), PacketFlags.Reliable);
                var appeared = await ExpectEventAsync<FriendOnlineEvent>(onlineReader, item => item.AgentIds.Contains(friend));
                Assert.Equal(new[] { friend }, appeared.AgentIds);

                grid.Simulator.Send(MessageId.OfflineNotification, 301, PresenceBody(friend), PacketFlags.Reliable);
                var vanished = await ExpectEventAsync<FriendOfflineEvent>(offlineReader, item => item.AgentIds.Contains(friend));
                Assert.Equal(new[] { friend }, vanished.AgentIds);

                // The buddy is formed by the accepted-friendship IM, as in the viewer; a self rights row then updates it.
                var acceptance = new SimInstantMessage(friend, GridFixture.Agent, Guid.NewGuid(), InstantDialog.FriendshipAccepted, "Friend", "", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 296, SimMessages.InstantMessage(friend, Guid.Empty, acceptance), PacketFlags.Reliable);
                await WaitForAsync(() => client.Friends.Buddies.Any(buddy => buddy.AgentId == friend), token);
                grid.Simulator.Send(MessageId.ChangeUserRights, 299, OwnRightsBody(friend, 0x01), PacketFlags.Reliable);
                await ExpectEventAsync<FriendRightsChangedEvent>(rightsReader, item => item.AgentId == GridFixture.Agent);
                Assert.Equal(0x01u, Assert.Single(client.Friends.Buddies, buddy => buddy.AgentId == friend).RightsTo);

                // ChangeUserRights: AgentData.AgentID names the related resident, the Rights block holds granted powers.
                grid.Simulator.Send(MessageId.ChangeUserRights, 302, RightsBody(friend, 0x0C), PacketFlags.Reliable);
                var changed = await ExpectEventAsync<FriendRightsChangedEvent>(rightsReader, item => item.AgentId == friend);
                var row = Assert.Single(changed.Rights);
                Assert.Equal(GridFixture.Agent, row.RelatedId);
                Assert.Equal(0x0Cu, row.Rights);
                Assert.True(changed.ModifyObjectsGranted);
                Assert.False(changed.ModifyObjectsRevoked);
                Assert.Equal(0x01u, changed.PreviousRightsFrom!.Value);
                Assert.Equal(0x0Cu, changed.NewRightsFrom!.Value);

                // Clearing the modify bit for a tracked buddy is reported as a revocation.
                grid.Simulator.Send(MessageId.ChangeUserRights, 307, RightsBody(friend, 0x08), PacketFlags.Reliable);
                var revoked = await ExpectEventAsync<FriendRightsChangedEvent>(rightsReader, item => item.AgentId == friend);
                Assert.True(revoked.ModifyObjectsRevoked);
                Assert.Equal(0x0Cu, revoked.PreviousRightsFrom!.Value);
                Assert.Equal(0x08u, revoked.NewRightsFrom!.Value);

                grid.Simulator.Send(MessageId.TerminateFriendship, 303, ExBody(friend), PacketFlags.Reliable);
                var ended = await ExpectEventAsync<FriendshipTerminatedEvent>(terminatedReader, item => item.OtherId == friend);
                Assert.Equal(friend, ended.OtherId);

                // A null OtherID terminates nothing, and a truncated presence block is ignored.
                grid.Simulator.Send(MessageId.TerminateFriendship, 304, ExBody(Guid.Empty), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.OnlineNotification, 305, new byte[] { 1, 2, 3 }, PacketFlags.Reliable);

                // Re-establish the buddy through an accepted-friendship IM; a self rights row no longer creates one.
                grid.Simulator.Send(
                    MessageId.ImprovedInstantMessage,
                    306,
                    SimMessages.InstantMessage(
                        friend,
                        Guid.Empty,
                        new SimInstantMessage(friend, GridFixture.Agent, Guid.NewGuid(), InstantDialog.FriendshipAccepted, "Friend", "", false)),
                    PacketFlags.Reliable);
                await WaitForAsync(() => client.Friends.Buddies.Any(buddy => buddy.AgentId == friend), token);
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

        [Fact]
        public async Task TrackAgentSendsFindAndTrackAndPublishesTheLocation()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var locations = client.Subscribe<FriendLocationEvent>();
            using var trackingEnded = client.Subscribe<FriendTrackingEndedEvent>();
            await using var locationReader = locations.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var trackingReader = trackingEnded.ReadAllAsync(token).GetAsyncEnumerator(token);
            var friend = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Friends.TrackAsync(friend, token);
                var find = await grid.Simulator.ExpectAsync(MessageId.FindAgent, token);
                Assert.Equal(GridFixture.Agent, new Guid(find.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(friend, new Guid(find.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(find.Body.AsSpan(32)));
                Assert.Equal(1, find.Body[36]);
                Assert.Equal(0d, BinaryPrimitives.ReadDoubleLittleEndian(find.Body.AsSpan(37)));
                var track = await grid.Simulator.ExpectAsync(MessageId.TrackAgent, token);
                Assert.Equal(friend, new Guid(track.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(friend, client.Friends.TrackedFriend);

                grid.Simulator.Send(MessageId.FindAgent, 307, AgentLocationBody(friend, 1000.5, 2000.25), PacketFlags.Reliable);
                var location = await ExpectEventAsync<FriendLocationEvent>(locationReader, item => item.PreyId == friend);
                Assert.Equal(1000.5, location.GlobalX);
                Assert.Equal(2000.25, location.GlobalY);

                // A presence change for the tracked avatar clears tracking, as LLAvatarTracker::processNotify does.
                grid.Simulator.Send(MessageId.OnlineNotification, 308, PresenceBody(friend), PacketFlags.Reliable);
                var endedTracking = await ExpectEventAsync<FriendTrackingEndedEvent>(trackingReader, item => item.AvatarId == friend);
                Assert.True(endedTracking.Online);
                Assert.Equal(Guid.Empty, client.Friends.TrackedFriend);

                await client.Friends.UntrackAsync(token);
                var untrack = await grid.Simulator.ExpectAsync(MessageId.TrackAgent, token);
                Assert.Equal(Guid.Empty, new Guid(untrack.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, client.Friends.TrackedFriend);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] AgentLocationBody(Guid prey, double x, double y)
        {
            var body = new byte[16 + 16 + 4 + 1 + 16];
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            prey.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            body[36] = 1;
            BinaryPrimitives.WriteDoubleLittleEndian(body.AsSpan(37), x);
            BinaryPrimitives.WriteDoubleLittleEndian(body.AsSpan(45), y);
            return body;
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

        private static byte[] OwnRightsBody(Guid friendId, uint relatedRights)
        {
            var body = new byte[16 + 1 + 20];
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            body[16] = 1;
            friendId.ToByteArray(bigEndian: true).CopyTo(body, 17);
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
