using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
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

                var start = client.StartConferenceAsync([peer], token);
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

                var pending = await Assert.ThrowsAsync<ConferenceException>(() => client.SendConferenceMessageAsync(invited, "not joined yet", token));
                Assert.Equal("ConferenceNotJoined", pending.Code);
                var accept = client.AcceptConferenceAsync(invited, token);
                var acceptPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("accept invitation", acceptPost.Body.Descendants("string").Single().Value);
                Assert.Equal(invited.ToString("D"), acceptPost.Body.Descendants("uuid").Single().Value);
                acceptPost.Response.SetResult();
                await accept;

                await client.SendConferenceMessageAsync(invited, "joined", token);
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