using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ResidentEventsKeepObjectOwnerIdentityAndReplyToFriendshipByTransaction()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var id = Guid.Parse("00000000-0000-0000-0000-000000000043");
            try
            {
                await grid.ConnectAsync(client, token);
                Send(104, 19, "Named object", "Task text");
                Assert.Equal(new ObjectInstantMessageEvent(id, sender, false, "Named object", "Task text", false),
                    await ExpectEventAsync<ObjectInstantMessageEvent>(events, _ => true));

                Send(105, 31, "Named object", "Task alert");
                Assert.Equal(new ObjectInstantMessageEvent(null, sender, false, "Named object", "Task alert", true),
                    await ExpectEventAsync<ObjectInstantMessageEvent>(events, _ => true));

                Send(106, 20, "Peer", "Not available");
                Assert.Equal(new DoNotDisturbMessageEvent(sender, "Peer", "Not available"),
                    await ExpectEventAsync<DoNotDisturbMessageEvent>(events, _ => true));

                Send(107, 38, "Peer", "Friendship offer");
                Assert.Equal(new FriendshipOfferEvent(sender, "Peer", id, "Friendship offer") { SourceRegionHandle = GridFixture.RegionHandle },
                    await ExpectEventAsync<FriendshipOfferEvent>(events, _ => true));
                await client.Friends.RespondToOfferAsync(id, false, token);
                var response = await grid.Simulator.ExpectAsync((MessageId)0xFFFF012A, token);
                Assert.Equal(48, response.Body.Length);
                Assert.Equal(id, new Guid(response.Body.AsSpan(32), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            void Send(uint sequence, byte dialog, string name, string text)
            {
                var message = new SimInstantMessage(sender, GridFixture.Agent, id, (InstantDialog)dialog, name, text, false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence, SimMessages.InstantMessage(sender, Guid.Empty, message));
            }
        }

        [Fact]
        public async Task TaskInventoryOfferCanBeDeclinedOnlyOnce()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var transaction = Guid.Parse("00000000-0000-0000-0000-000000000043");
            try
            {
                await grid.ConnectAsync(client, token);
                var offer = new SimInstantMessage(sender, GridFixture.Agent, transaction, (InstantDialog)9, "Scripted object", "A fixture", false);
                var incoming = SimMessages.InstantMessage(sender, Guid.Empty, offer);
                incoming[^6] = 6;
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, incoming);

                var received = await ExpectEventAsync<InventoryOfferEvent>(events, _ => true);
                Assert.Equal(new InventoryOfferEvent(sender, "Scripted object", transaction, InventoryOfferSource.Object, 6, null, "A fixture"), received);
                await client.Inventory.RespondToOfferAsync(transaction, null, token);
                var response = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.Equal(11, response.Body[82]);
                Assert.Equal(sender, new Guid(response.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(transaction, new Guid(response.Body.AsSpan(83, 16), bigEndian: true));
                Assert.Equal(new byte[] { 1, 0, 0 }, response.Body[^8..^5]);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RespondToOfferAsync(transaction, null, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StoredDirectMessagesExposeTheSimulatorTimestamp()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000042");
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Chat.RequestOfflineMessagesAsync(token);
                var retrieval = await grid.Simulator.ExpectAsync(MessageId.RetrieveInstantMessages, token);
                Assert.Equal(32, retrieval.Body.Length);

                var message = new SimInstantMessage(sender, GridFixture.Agent, Guid.Empty, InstantDialog.Direct, "Peer", "Stored text", false);
                var incoming = SimMessages.InstantMessage(sender, Guid.Empty, message);
                incoming[81] = 1;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(incoming.AsSpan(99), 1700000000);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, incoming);
                var received = await ExpectEventAsync<InstantMessageReceivedEvent>(events, _ => true);
                Assert.Equal(new InstantMessageReceivedEvent(sender, "Peer", "Stored text")
                {
                    IsOffline = true,
                    SentAt = new DateTimeOffset(2023, 11, 14, 22, 13, 20, TimeSpan.Zero),
                }, received);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ConferenceWaitsForStartReplyAndRequiresAcceptingAnInvitation()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var created = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var invited = Guid.Parse("00000000-0000-0000-0000-000000000044");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var start = client.Chat.StartConferenceAsync([peer], token);
                var startPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("start conference", startPost.Body.Descendants("string").Single().Value);
                Assert.Equal(peer.ToString("D"), startPost.Body.Descendants("array").Single().Element("uuid")?.Value);
                var temporary = startPost.Body.Descendants("key").Single(key => key.Value == "session-id").ElementsAfterSelf().First().Value;
                startPost.Response.SetResult();
                Assert.False(start.IsCompleted);

                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{temporary}</uuid>
                    <key>session_id</key><uuid>{created:D}</uuid></map></map>
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map><key>id</key><uuid>{invited:D}</uuid>
                    <key>from_id</key><uuid>{peer:D}</uuid><key>from_name</key><string>Peer</string>
                    <key>message</key><string>Invitation text</string></map></map></map></map>
                    """));
                Assert.Equal(created, await start);
                Assert.Equal(new ConferenceInvitationEvent(invited, peer, "Peer", "Invitation text"), await ExpectEventAsync<ConferenceInvitationEvent>(events, _ => true));

                var pending = await Assert.ThrowsAsync<ConferenceException>(() => client.Chat.SendConferenceMessageAsync(invited, "not joined yet", token));
                Assert.Equal("ConferenceNotJoined", pending.Code);
                var accept = client.Chat.AcceptConferenceAsync(invited, token);
                var acceptPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("accept invitation", acceptPost.Body.Descendants("string").Single().Value);
                Assert.Equal(invited.ToString("D"), acceptPost.Body.Descendants("uuid").Single().Value);
                acceptPost.Response.SetResult();
                await accept;

                await client.Chat.SendConferenceMessageAsync(invited, "joined", token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var outgoing));
                Assert.Equal(InstantDialog.SessionMessage, outgoing.Dialog);
                Assert.Equal(invited, outgoing.Conversation);
                Assert.Equal("joined", outgoing.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
